# Harness and CI

All automation is F#: `build.fsx` (<= 30 LOC, dispatch only) `#load`s `.harness/*.fs` modules,
following fsion v0.2.0's layout. No `.sh`, `.mjs`, `.ps1` or hand-written `.js` files are tracked
(`filetype-guard`). Scripts contain no `#r "nuget:"` references, so the script session resolves
nothing at run time and runs identically under:

- `fsion build.fsx -- <cmd> [args]`: local fast path (fsion v0.2.0 thin client + warm `fsiond`).
  Release bundles target `net10.0`, so harness code must compile on both the .NET 10 FSI and the
  .NET 11 `dotnet fsi`: no .NET 11-only APIs in `.harness/`, and no loading of ghcp's net11
  assemblies into the script session. Anything that needs ghcp types runs as a child process
  (`tools/Ghcp.ContractExport`, the published binaries).
- `dotnet fsi build.fsx <cmd> [args]`: CI and fallback.

`Cli.parse` drops a leading script path and an optional leading `--`, so both argv shapes parse
the same. Exit codes: `0` pass, `1` check failure, `2` usage error.

## Canonical command list

This table is the single source; `AGENTS.md` links here and goals name the subset they deliver.

| Command | Does | Lands in |
|---|---|---|
| `build [--configuration Release]` | `dotnet build Ghcp.slnx` (locked restore, `-warnaserror`) | 0001 |
| `test [--filter <expr>]` | JIT run of `Ghcp.CodecTests` and `Ghcp.HostTests`; reuses the attested Release build of the same tree with `dotnet test --no-build --no-restore` (see "Test build reuse") | 0001 |
| `test --aot` | publishes `Ghcp.CodecTests` NativeAOT for the host RID into `artifacts/aot-tests/<rid>/`, runs it, and requires the same TRX `total` and `passed` counts as the JIT run with zero failures | 0002 (TRX comparison from 0007a) |
| `test-egress [--expect-denied]` | runs the `[Explicit]` canary suite `tests/Ghcp.TestEgress.Canary` JIT, then NativeAOT for the host RID: the loopback cases must pass with 0 violations, the TEST-NET-1 `192.0.2.1:9` cases (500 ms timeouts) must fail with exactly 3 attributed violations, a never-stopped test-owned connect activity must produce 1 `pending` violation, a reflection-disposed listener and an early session end must both fail the run, a non-loopback connect that starts after the session seal must fail the whole process (whether it stops or is still running at exit) while a loopback one is allowed, a test cannot seal the session early through the public hook and a result override cannot hide its violation, the lifecycle API must stay internal, failing runs must still leave a report, and the detector self-check must pass (30 cases). Denied mode (`--expect-denied` or `GHCP_TEST_EGRESS_EXPECT_DENIED=1`, set by the `egress-deny` job) also requires `network_unreachable` in under 1 s and a flagged reverse-DNS case (34 cases). `test` and `test --aot` additionally require one clean egress report per suite process (section "Test egress guard") | 0002b |
| `publish [--rid <rid>]` | `dotnet publish src/Ghcp -c Release -r <rid>` (default host RID); fails on any IL2xxx/IL3xxx; prints size and whether UI assets are embedded | 0001 |
| `smoke [--rid <rid>] [--no-publish] [--json [<path>]] [--require-ui]` | publishes ghcp + mock, runs the AOT smoke script; `--no-publish` reuses `artifacts/publish/<rid>`; `--json` emits `{schema_version, ok, checks:[{name, status, detail}]}` to stdout or the given path; `--require-ui` asserts `/dashboard` is 200 | 0001 (`--require-ui` from 0017a; JSON file output from 0007a) |
| `mock [--port <p>] [--connect-proxy <p>] [--proxy-log <path>] [--socks-require-auth <user:pass>] [--tls-port <p> --tls-dir <dir>] [--tls-front <p>]` | runs `Ghcp.MockUpstream`. `--connect-proxy` serves HTTP `CONNECT`/absolute-form and sniffs SOCKS5 on the same loopback listener. The stub relays only to loopback and records the method and authority in JSONL (`--proxy-log` sets the path). `--socks-require-auth` requires RFC 1929 with synthetic credentials. `--tls-port` adds HTTPS with a throwaway leaf and writes only public `ca-a.pem` and `ca-b.pem` to `--tls-dir`. `--tls-front` adds the separate benchmark TLS front. With `GHCP_MOCK_CAPTURE_DIR` set, received upstream requests are appended to `<dir>/*.jsonl` | 0001 (HTTP proxy flags 0004, SOCKS5 and HTTPS 0004c, `--tls-front` 0022) |
| `gate [--group build\|guards\|tests\|all] [--check <id>]... [--skip <id>]... [--json [<path>]] [--no-publish] [--cells <Configuration>]... [--cell-rids <Rid|no-rid>]...` | runs the check registry; repeatable `--check`/`--skip` select named checks inside the group; `--no-publish` makes `smoke` reuse the published binaries; `--cells` (repeatable, one Configuration each) with `--cell-rids` (repeatable, default `no-rid`) narrows a repository C# guard scan to the named build cells, `--cells all` keeps the whole matrix, and a selection that matches none of a guard's cells fails instead of scanning nothing; that is how CI splits the guard batch across runners. The cell values are plain flag values, so the selector adds no string splitting of its own. JSON includes complete structured guard findings and, for runs that scanned through the analyzer host, `analyzerMemory` (the child's peak working set/private bytes, budget and per-request `wallMs`). | 0001 |
| `list [--json]` | lists checks and groups | 0001 |
| `loc-guard` | LOC cap + ratchet (below) | 0001 |
| `naming-guard` | rules R1-R7 and the R8 ui pass (slice-map.md) | 0001 (R1-R7), 0017a (R8) |
| `platform-guard` | rule R9: OS checks only under `<project>/Platform/`, including `using static` and `using Os = ...` aliases of the OS APIs; interop (`LibraryImport`, `DllImport`, `NativeLibrary`, `UnmanagedCallersOnly`, function-pointer types) only under `Platform/`; `R9.native-library-load` bans `NativeLibrary.Load`/`TryLoad` in `src/` code, including whitespace variants and `using static System.Runtime.InteropServices.NativeLibrary`; outside `Platform/` only `M365BrokerChain` handles more than one M365 backend, and the backend types are named only in `PlatformRegistration` (test projects exempt) 0002d: Roslyn semantic model; `R9.os-check-outside-platform`, `R9.platform-directive`, `R9.interop-outside-platform`, `R9.native-library-load`, `R9.broker-type`, `R9.broker-seam`. | 0002 (OS checks), 0019 (interop, M365 backend naming), 0019a (native-load rule) |
| `slice-deps-guard` | cross-slice reference allowlist (`.harness/slice-dependencies.txt`), including unqualified sibling-slice names and `global using` | 0002 |
| `workflow-guard` | every `uses:` pinned to a 40-hex SHA with a `# vX.Y.Z` comment; `permissions:` a block granting `contents: read` (`write` only in `release.yml`), with no write scope beyond that allowlist at workflow or job level; telemetry 1 wherever it is set, block or flow mapping; `ci.yml` tier-1 matrix exactly win-x64, linux-x64, osx-arm64; every `actions/setup-dotnet` step sets both `global-json-file: global.json` and `dotnet-version` equal to the exact .NET 10 SDK version in `.harness/dotnet10-sdk.txt` (D13; no wildcard); the `egress-deny` job runs on `ubuntu-24.04`, has no `continue-on-error`, and its `run:` contains `unshare --net`, `setpriv --reuid`, `GHCP_TEST_EGRESS_EXPECT_DENIED=1` and `build.fsx gate --group tests` (`WF.egress-deny-job`); the `guards` job checks out with `fetch-depth: 0` and resolves `GHCP_EVIDENCE_BASE` per event (`WF.guards-full-history`); `ci.yml` artifact names and capture run directories are drawn from the registered attempt-stable sets, so a failed-only rerun reads the name a skipped producer uploaded (`WF.artifact-rerun`, `WF.capture-run`) | 0002 (egress-deny job from 0002b; full-history/base from 0002c; rerun rules 2026-12-29) |
| `filetype-guard` | rejects tracked `*.sh`, `*.ps1`, `*.mjs`, `*.cjs`, `*.js`; rejects tracked `bin/`, `obj/`, `node_modules/`, `artifacts/` | 0002 |
| `lockfile-guard` | every project has `packages.lock.json`; `pnpm-lock.yaml` present when `ui/` exists; every `nuget.config` (root or nested) names only nuget.org; registry.npmjs.org for `ui/`; no `IL2`/`IL3` in `NoWarn`/`WarningsNotAsErrors` and no `SuppressTrimAnalysisWarnings`/`IlcTreatWarningsAsErrors=false`; `Ghcp.CodecTests` has no TestHost reference, lock entry or `Directory.Build.*` import, and no project references `Ghcp.HostTests` 0002d: `XDocument` with line info and evaluated MSBuild `-getProperty` values; `LOCK.feed`, `LOCK.il-nowarn` raw+evaluated with the single SDK `IL2121` exemption, `LOCK.unrestored`, `LOCK.testhost-codec`. | 0002 |
| `dependency-guard [--binaries <dir>]` | D17 (aot-and-dependencies.md "Guards"), module `.harness/DependencyGuard.fs`. No `Microsoft.Identity.*` ID in project, props, targets or lock files; the C# rule remains `Microsoft.Identity.Client*`. `DEPEND.tracked-native` rejects tracked `msalruntime*` names except C# and Markdown, and tracked `microsoft.identity.*.nupkg` files. The binary half (default `artifacts/publish/<rid>`) rejects prohibited names, embedded pinned image prefixes or unsigned images, and the UTF-8 NativeInterop DLL module name. No fetch cache is required to scan binaries. 0002d: Roslyn source model, `XDocument` XML values and STJ lock-file ids for the source half. | 0019 (source half, file names), 0019a (expanded packages, tracked files, binary content) |
| `msalruntime-fetch [--feed <url>]` | Downloads the pinned NativeInterop nupkg over HTTPS into git-ignored `artifacts/msalruntime/`, verifies the package plus file, 4 KiB prefix and unsigned-image SHA-256 pins for both RIDs, and extracts only the two pinned entries. The command is cross-platform; CI runs it only on win-x64 before the cache-backed self-test cases and before tier-1 tests. The offline guards core reports the NativeAOT fixture as `not run (no cache)`; on win-x64 CI a missing cache fails the fixture. | 0019a |
| `secret-log-guard` | `[LoggerMessage]` templates and `Log*` calls contain no `token`/`tokens`, `authorization`, `bearer`, `password`, `prompt`, `body` placeholder words (project-wide `const string` templates resolved; only the named counter placeholders allowlisted) 0002d: Roslyn semantic model over `LoggerMessageAttribute` parameters using `Identifier.words` (`SnakeCaseLower`) and the counter sequences; logging members are banned by `BannedApiAnalyzers`. | 0002 |
| `trust-guard` | Goal 0004c mechanical trust rules over C# sources under `src`, `tools`, `tests`: rule ids `TRUST.banned-store-access` (store/validation APIs and `CertificateChainPolicy` assignments including `??=`; excludes the read-only snapshot), `TRUST.banned-certificate-context` (`SslStreamCertificateContext` everywhere), `TRUST.banned-verification-flags` (`src` only), `TRUST.snapshot-allowlist` (snapshot exact-line allowlist over code-only lines, where comments and string/char literal text are blanked and interpolation holes are lexed as code: lines containing `X509Store`, `OpenFlags` or the identifier `store` must, after trim, be `using var store = new X509Store(name, location);`, `store.Open(OpenFlags.ReadOnly);` or `foreach (X509Certificate2 certificate in store.Certificates)`), `TRUST.unicode-escape` (`\uXXXX`/`\UXXXXXXXX` in code, including interpolation holes, in every scanned file; literal text stays legal), `TRUST.shadow-trust-type` (no declaration of a type named `OpenFlags`, `X509Store`, `StoreName` or `StoreLocation`, or an extension method named `Open`, in any scanned file), `TRUST.remote-callback-allowlist` (callback only in `UpstreamTrustAnchors.cs`), `TRUST.handler-factory-allowlist` (handler construction and `AddHttpClient(` only in `CopilotHttpClientSetup.cs`), `TRUST.macos-key-storage` (`PersistKeySet`/`MachineKeySet` banned). Scope (operator decision): a lint against accidental or obvious OS-store writes and trust bypasses by authors, not a sandbox against deliberate multi-file obfuscation (reflection, shadow types, string-built type names); the mandatory Opus review catches those. The shadow-type declaration ban is cheap hardening of the obvious case 0002d: Roslyn semantic model plus `TRUST.banned-name-literal` and `TRUST.create-client-constant`. | 0004c |
| `secrets` | `gitleaks dir` over tracked files; `SKIP` locally if gitleaks is absent, required when `CI=true` | 0002 |
| `egress-guard` | `EGRESS.detector-missing`: every `tests/*/*.csproj` referencing TUnit has a `ProjectReference` to `tests/Ghcp.TestEgress` 0002d: `XDocument` project items (any quoting) and evaluated fallback `Compile` item in `tests/Directory.Build.targets`. | 0002b |
| `evidence-guard` | mutation evidence rules `MUT.*` over `docs/evidence/`, plus the goal-lifecycle check (section "0002c delivery notes"); committed artifacts are validated when present, while a row whose descriptor and both logs are all absent is an uncommitted plan entry whether the goal is frozen or not. Uncommitted red rows must carry the mechanical Done-when (`MUT.mechanical-done-when`): exact evidence Done-when and base-red/must-fail headings, the goal file's mechanical Done-when heading, the hand-written `probes/parse-mutation-plan.ts`, valid threshold-covered TRX test cites and a non-empty code-span mutation coordinate. The detail names the merge base and source, counts canonical tables, red rows and HEAD-line fallbacks, and lists admitted shared signatures | 0002c |
| `source-literal-guard [--configfile <path>] [--json <path> \| --write-unions]` | verifies protocol source rules, adapter counts and generated bindings in the 0002d analyzer host; writes the structured analyzer report to `artifacts/source-literal-guard.json`. `--json <path>` writes a separate findings-only report; `--write-unions` instead emits the canonical IR union manifest. | 0007a |
| `oracle-regen --check` | Runs generators twice with the pinned ghc-proxy checkout and Bun; compares output bytes and provenance manifests. | 0007a |
| `corpus-capture --cli <prefix> --install <cli-install.json> --out <dir> --method <m>` | The recorded-corpus driver (`CorpusCapture.fs`). Every precondition is checked through an API: Linux, `Environment.IsPrivilegedProcess` false, only loopback interfaces `Up`, and a TCP connect to `192.0.2.1:9` that fails within 500 ms; the enforcement record carries `{method, uid, interfacesUp, egressProbe}`. It refuses to record when `cli-install.json` disagrees with `capture/cli-pin.json` or when `claude --version` differs from the recorded `versionLine`. It starts the mock in `--messages-script` mode on a free loopback port, runs every `capture/prompts.json` entry as `claude -p ... --output-format json` with a cleared environment (`env -i` semantics: `HOME`, `USER`, `LOGNAME`, `TMPDIR`, `ANTHROPIC_BASE_URL`, a run-time dummy key, telemetry and autoupdater off, no proxy), redacts each body inside the sandbox with `CorpusRedaction` (run-time substitutions, the fixed 1x1 PNG, prose filler of identical UTF-8 byte length, and the structural raw-vs-redacted check), deletes the scratch tree, and writes `capture-record.json`. Any `served: false` line aborts the run with nothing published. | 0007b |
| `corpus-capture --list-artifacts <runId>` | Reads `repos/{owner}/{repo}/actions/runs/<id>/artifacts` with STJ, downloads each zip and enumerates it with `ZipArchive` into `docs/evidence/0007b-real-request-corpus/artifact-listing.json`. | 0007b |
| `corpus-guard [--json <path>]` | The four corpus checks in `CorpusGuard.fs`: manifest field equality, prose/filler rules mirrored from the redactor, the content classes (`non-json`, `host`, `email`, `home-path`, `key-prefix`, `jwt`, `auth-header`, `blob`) over every file under `tests/*/Fixtures/Corpus/`, and the minimum (`realUnique >= 40`, `allUnique >= 50`, counted over SHA-256 of the committed request bytes). `--json <path>` writes `{schema:1, realUnique, allUnique, files, findings:[{rule, path, pointer, message}]}`; the gate check `corpus-guard` embeds the same numbers in its detail. No regex, no gitleaks. | 0007b |
| `evidence-clauses --trx <dir>` | Requires passing TRX for all four suites (`test/codec`, `test/host`, `test-aot/jit`, `test-aot/aot`) from each tier-1 RID and `egress-deny`. Validates artifact digests and a common CI commit, run and attempt, then writes `clauses.check.json` with all 16 report keys and digests plus the verified self-test artifacts. | 0007a |
| `evidence-clauses --verify` | Checks the committed receipt, including all 16 TRX report keys, the guard artifact, the 63 filtered counts bound to the same CI run and attempt, and passing smoke reports for all tier-1 RIDs. Requires exact coverage against the CI code commit’s plans, evidence-only changes since that commit, and clean regeneration against the pinned reference. | 0007a |
| `trx-counts --capture --trx <dir> --thresholds <file\|dir> [--source <gate-trx-dir>]` | Tier-1 CI only. Derives every threshold's filtered counters from the single Gate test TRX (`--source`, default `artifacts/test-results/test`) without re-running tests, writes the filtered TRX and CI origin per project/RID/class, and fails on any threshold, project, completion, or class-scope mismatch. `--thresholds` accepts one plan file or the `docs/evidence` root; the 0007a plan writes at `<dir>`, every other goal under `<dir>/<goal short id>`. | 0007a |
| `trx-counts --trx <dir> --thresholds <path> --out <path>` | Reads `<dir>/<project>/<rid>/<class>.trx` and `ci-run.json` for every tier-1 RID and threshold. Requires matching TRX digests, a common original commit, run and attempt, the requested job/RID/project/class, passing XML counters at or above each threshold, and a non-existent `--out` path (refuses to overwrite or delete any pre-existing file). | 0007a |
| `format` | `dotnet format --verify-no-changes` | 0002 |
| `deprecated-field-guard [--captures <dir>] [--json <path>]` | decision 15: fails if any captured upstream request contains a field on its wire's (and target version's) list in `.harness/deprecated-fields.json` (canonical-ir.md section 4). Default mode scans git-tracked expected-upstream fixtures, which declare their upstream wire in strict per-directory file-name shapes: `tests/**/Fixtures/**/<case>.out.<wire>.json` and `bench/scenarios/**/upstream.<wire>.json`, `<wire>` = `chat`, `responses` or `messages` (a translated Messages -> Chat case is `.out.chat.json`). `--captures` scans only `requests-*.jsonl` mock capture files, taking the wire from the captured request path (`/chat/completions`, `/responses`, `/v1/messages`). `--json <path>` writes `{scanned:int, findings:[{rule,path,line,message}]}` with `Utf8JsonWriter` in either mode, and the exit code is unchanged. Zero scanned files is a failure, and `self-test` asserts a non-zero count | 0005b (Chat list, both modes), 0006 (Messages list), 0008 (Responses list) |
| `self-test [--filter <case>] [--json [<path>]]` | runs guard fixtures and proof cases; `--filter` selects one exact case and fails if none matches; `--json` emits `{schema:1, cases:[{name, passed, rule, ms, rules, detail}]}` to stdout or the given path, with `passed` a boolean | 0001 (loc, naming), 0002 (rest), 0002c (`--filter`, evidence fixtures), 0002d (JSON), 0007a (no-match failure) |
| `self-test --list-expected` | prints the independently maintained self-test name list for 0007a; it is not derived from the runtime registry | 0007a |
| `scan-host [--json <path>]` | runs the analyzer host on `src/Ghcp` and writes `{schema:1, rid, host, findings}` on every tier-1 RID | 0002d |
| `scrape-guard [--baseline] [--json]` | FCS typed-tree meta-guard: banned scraping APIs, process rules, hash directives, primitives, docs, list format and waiver ratchet; `--baseline` lowers counts only | 0002d |
| `scan-parity --old <json> --new <json> [--reconcile <file> --old-root <dir>] [--json <file>]` | compares finding multisets, verifies moves and comment-only exceptions, and can write JSON; `newRule` permits only the [D11 `fail-prompt` move from `SECRETLOG.banned-placeholder` to `RS0030`](../evidence/0002d-parser-rule-security-guards/parity-reconciliations/secret-log-guard.fail-prompt.json) | 0002d |
| `ui [--check]` | `pnpm install --frozen-lockfile`, `pnpm build`, `pnpm test`, `svelte-check` (0 warnings); precompresses `ui/dist` (Brotli q11 + gzip 9, BCL) into `artifacts/ui/` with `manifest.json` (paths, content types, SHA-256 per file for `selfcheck` integrity; not used for HTTP caching) | 0017a |
| `ui-contract [--check] [--dir <path>]` | builds/runs `tools/Ghcp.ContractExport` in Release (`dotnet run --project tools/Ghcp.ContractExport/Ghcp.ContractExport.csproj -c Release --no-restore --`, no pnpm/Node/`ui/`); writes the checked-in schema snapshots `contract/dashboard/*.schema.json`; `--dir` targets another snapshot directory; `--check` compares byte-for-byte and fails on drift naming the relative paths. 0017a adds `--ts <path>` and programmatic `json-schema-to-typescript` generation through `ui/scripts/generate-contract.ts` (fixed root names from file stems, derived aliases; no schema edits) | 0016c (schema snapshots only), 0017a (TS generation) |
| `cli-contract [--check] [--dir <path>]` | runs `tools/Ghcp.ContractExport --cli` (Release, `--no-restore`, no pnpm/Node) and writes/checks `contract/cli/{debug,selfcheck}.schema.json`; `--dir` targets another snapshot directory; the guards gate runs `--check`, which compares byte-for-byte and names any drifted relative path | 0021a |
| `release-assets --rid <rid> --tag <tag> --input <dir> --notices <path> --out <dir>` | deterministic release archive `ghcp-<tag>-<rid>.zip` (`win-*`) or `.tar.gz` containing exactly `ghcp[.exe]` + `THIRD_PARTY_NOTICES.md` (fixed mtime/modes); prints `<sha256>  <filename>` | 0021b |
| `release-checksums --dir <dir> --out <file>` | writes sorted ordinal `<64-hex>  <filename>\n` lines (UTF-8 no BOM, LF) for every archive in `<dir>`; refuses an empty set | 0021b |
| `ui-e2e [--json [<path>]]` | self-contained: every invocation first runs the `ui` build (frozen install, policy, Vite, Vitest, svelte-check, budgets, fresh `artifacts/ui/manifest.json`) and then publishes ghcp + mock for the host RID with those assets (never reuses a stale bundle or an existing published binary); ghcp is published with the M365 test seam (`-p:GhcpE2eSeams=true`, which compiles the seam sources that release and Debug-without-the-property builds drop) into its own `artifacts/ui-e2e/publish/<rid>` base so the seam binary never replaces `artifacts/publish/<rid>` and started with `GHCP_E2E_M365_FAKE=1`, so the panel case runs hermetically; it seeds a routed home (`ghcp auth --account work` and `ghcp auth --account personal` against the mock, then `config.json` `accountRouting`), starts both on loopback ephemeral ports with a temp `GHCP_HOME`, and runs Playwright (TS in `ui/e2e`, via pnpm) against them; verifies exactly 7 logical cases in the `dark` and `light` projects, 0 skipped/flaky, and 12 non-empty screenshots; prints `PASS`/`FAIL <case>` plus `ui-e2e: N/7 cases passed`; `--json <path>` writes the schema-1 report `{schema, ok, cases:[{name, passed, detail, themes:{dark, light}}], screenshots:[{path, bytes, sha256}]}` and keeps the human lines, `--json` alone prints only the JSON; a mutation red proof sets `GHCP_UI_E2E_BUILD_ONLY=1`, which keeps install/policy/Vite/budgets/`artifacts/ui` and skips only the Vitest/svelte-check gate the mutation also fails (never set by CI or a normal run) | 0017b |
| `bench micro\|baseline-setup\|macro\|equivalence\|cold-start\|size\|report\|compare` | performance.md | 0001 (`macro` S1 ghcp vs direct only), 0002 (`report`, `compare`, `micro`), 0022 (rest) |

`gate` groups: `build` (build, format, harness-compile), `guards` (all guards, including
`deprecated-field-guard` in fixture mode, plus `self-test`, plus `analyzer-memory` over the analyzer
child those checks started), `tests` (smoke, test, test --aot,
test-egress, then `deprecated-field-guard-captures` over this run's own
`artifacts/mock-captures/runs/<run-id>/{test,smoke}` sources). Default `all`. CI splits the `guards`
group into the cell-independent static checks, the C# batch guards split across one job per build
cell (the five batch guards evaluate `Debug`/`Release` against no RID and the three tier-1 RIDs, and
`banned-api` adds the two arm64 RIDs in its own cell jobs, so every evaluated cell still runs on its
own runner with its own analyzer-memory budget), scrape, self-test, win-x64 cache-backed self-test
and CLI checks; the aggregate `guards` check requires all of them, so a guard that stops rejecting
its `fail` fixture fails the PR.

Goal 0007a adds `source-literal-guard` to `guards` and plants compiler cases in `self-test`.
It uses the [0002d analyzer host](#parser-rule), not a separate compiler loader or restore.
The 0007a standalone `parsers-only` self-test is removed: `scrape-guard` covers harness
code through typed F# trees, and `banned-api` covers C# banned APIs through Roslyn.
New guards and test tools follow the same parser rule.

## Test build reuse

`dotnet test` restores and builds its project unless told not to, so the `test` check used to pay a
second restore and compile for outputs the `build` check had just produced. A Release `build` writes
`artifacts/build-stamp.json`: `{schema:1, fingerprint}` where `fingerprint` is SHA-256 over every
committable file's path and content hash — the index plus untracked, non-ignored files
(`Repo.committableFiles`) — plus `artifacts/ui/manifest.json` when the dashboard bundle exists, because
the product project embeds that git-ignored bundle. The fingerprint is computed **before** the build and
the stamp is written only when the build succeeds and the tree did not change while it ran, so a file
edited mid-build is never certified. `test` runs `dotnet test --no-build --no-restore` for a project only
while the stamp's fingerprint equals the recomputed one and the project's `bin/Release/<tfm>/<project>.dll`
exists; otherwise it restores and builds exactly as before. Every command that writes those outputs
removes the stamp before it starts — the Release `build` and the rebuild path of `test` — so a failed,
timed-out or killed build, or a `test` that had to rebuild, can never leave an earlier success standing in
for it. A Debug build never touches the stamp. The decision is computed once per test project run and
returned with the result, so the check detail cannot disagree with what ran. The fingerprint is
content-based on purpose: a pre-push gate usually runs with uncommitted work, and that tree must still
reuse the build it just made. `ci.yml` uploads the stamp with the `tier1-build` bin/obj artifact, so the
JIT test jobs, and the `egress-deny` job that downloads the same artifact, skip the second restore and
compile; the check detail reports `build reused` per suite, so a silent fallback to the build path is
visible in the gate log.

`ui-e2e` is its own CI job and **not** a `gate` group member: it rebuilds `ui` and republishes ghcp
and the mock upstream, so it belongs to the browser-proof job (or a local `build.fsx ui-e2e` run),
never to a local gate group. Its evidence layout is `docs/evidence/<goal>.md` plus that directory's
`count-thresholds.json`, `ui-counts.json`, `base-red.json`, `fixtures.manifest.json`, `probes.manifest.json`,
`scope-coverage.json` and `probes/` (mdast+GFM count/mutation parsers, `check-generators`); 0017b owns the
Requests layout, 0018 the configure-views layout and 0020 the M365 panel layout. Generated mutation descriptors and red/green `ui-e2e --json`
logs are local or CI
artifacts, never committed for new goals; when they are cited, `EvidenceResults.mutationPathAllowed`
admits `ui/` as a mutation root in addition to `src/`, `tools/`, `tests/`, `.harness/` and `bench/`,
and the red/green logs are the harness JSON (`{schema:1, cases:[{name, passed, detail}]}`) whose
cited case carries its pinned Playwright assertion label in `detail`. The `ui-e2e` CI job uploads
`artifacts/ui-e2e/` (`results.json` + 12 screenshots) as `ui-e2e-main`; it downloads no tier-1
artifact and is not a ruleset-required context.

## 0001 delivery notes

- Registered checks are `build`, `loc-guard`, `naming-guard`, `self-test`, `test`, `smoke`; groups are
  `build`, `guards`, `tests`, `all`. `format`, `test --aot`, `platform-guard`, `slice-deps-guard`,
  `workflow-guard`, `filetype-guard`, `lockfile-guard`, `secret-log-guard`, `secrets`, `harness-compile`
  and the `.harness/Ghcp.Harness.fsproj` land in 0002.
- `naming-guard` checks R1 (at most one top-level type matching the file name, no top-level
  statements), R2 (duplicate type names), R3 (banned type suffixes), R4 (banned folder names),
  R5 (namespace matches the folder path), R6 (endpoint file for each slice in `GhcpEndpointMap`)
  and R7 only for `codec-testhost-reference` (no TestHost reference in `Ghcp.CodecTests`).
  `<Subject>Tests` naming and fixture mirroring land with `harness-compile` in 0002.
- `test [--filter <expr>]` forwards the expression to TUnit as `-- --treenode-filter <expr>`
  (for example `/*/*/GhcpApiBaseUrlTests/*`). A project with no matching tests exits 8 and is reported
  as "no tests matched the filter"; only a project that fails for another reason fails `test`.
- `publish` publishes `ghcp` for the host RID into `artifacts/publish/<rid>/` and puts the mock/load
  executables in separate directories under `artifacts/publish-tools/<rid>/`. It fails on any
  IL2xxx/IL3xxx line, checks banned dependency file names before and after staging, and prints
  each binary's size, the `ghcp --version` exit code and whether UI assets are embedded. The product
  directory contains only the executable and optional PDB, without SDK sidecars.
- `smoke` publishes `ghcp` and `ghcp-mock` (or, with `--no-publish`, reuses them from
  those directories), starts both on ephemeral loopback ports and asserts the Goal 0001 cases
  (a)-(f). Mock error injection uses `POST /__mock/control` with `{"errorStatus": <code>|null}`,
  `--token-status` for a rejected exchange and `--api-base` for a refused upstream. The mock rejects a
  token exchange without `authorization: token mock-github-token` and a chat request without
  `Authorization: Bearer mock-copilot-token-0001` plus `copilot-integration-id: vscode-chat`.
  M365 smoke checks the CLI grammar and backend status on every RID and the unsupported-token
  exit on Unix. On Windows it activates the factory and queries its interop interface; it never
  discovers a provider, enumerates accounts, or calls a token endpoint.
  `bench macro` (rewritten by 0022) publishes the three binaries unless `--no-publish` reuses them,
  runs `Ghcp.LoadClient` with interleaved repetitions over `direct`, `ghcp`, `node` and `bun`
  (warmup then measured window per repetition) in rule-3 isolated environments, and writes schema
  version 3 summary rows under `bench/results/` (from 0024). Legacy 0001 rows keep `run_kind: "ghcp-only"`,
  `stage: "pre-parity"`, `source{commit,dirty}`, per-target `measured_requests`, `errors`,
  `latency_us` and `overhead_us`; `bench report` selects one clean release-candidate commit and
  excludes them, so no ghc-proxy ratio is ever computed from a legacy row. New macro results carry `kind: "macro"`, `fingerprint`,
  pinned settings, `isolation` (redirected variables, absolute candidates, headline flag),
  per-target `intervals` (`latency`, `ttfb`, `event` p50/p99 at 10,000 stratified resamples, seed
  `20260102`), a `samples` block with per-channel counts and one SHA-256 digest, `cpu`, `rss`, optional
  `gc`, `comparisons` (including the TTFB `ttfb_ratio_p50`), `floor_us` and top-level
  `overhead_us`/`baseline_overhead_us`, so `bench compare`, `bench report` and `bench headline` read the
  emitted intervals without raw arrays; schema v2 rows stay readable by bootstrapping their samples.
  Every measured window must have at least one request and
  zero errors. The load client writes its result — including every raw latency sample — to the path
  it is given with `--result-file`, and keeps stdout for diagnostics: a 200,000-request window is
  larger than `Proc.MaxCaptureBytes` (1 MiB), whose elided middle leaves a JSON suffix that parses
  as nothing.
  `bench profile` (Goal 0023 phase A) reuses that same process, isolation, affinity and load path
  but writes no `bench/results` row: it derives per-target attribution (quantiles through p999,
  CPU µs/request, CPU share of p50, allocated bytes/request, gen0/1/2 and pause per 100k, RSS,
  overhead and ratio CIs, and a fixed + µs/KB fit across scenarios) and writes one diagnostic JSON
  under `artifacts/bench-profile/`. `bench cold-start --phases` adds the spawn -> first accepted
  connection timestamp so first-200 latency can be split.
- `smoke` runs nine cases: the Goal 0001 (a)-(f) cases plus a `ghcp start --host 0.0.0.0` run against
  the `--token-status 401` mock, which asserts the non-loopback exposure warning on stderr (the call
  site in `StartCommand.RunAsync`, not the warning function in isolation).
- Goal 0013a adds two smoke checks in `.harness/SmokeAccountRouting.fs` (called once from
  `Smoke.fs` so it stays under its LOC ratchet): `Goal 0013a hostname routing and 421` provisions one
  named account through the published `auth`, serves it with `accountRouting`, asserts the three
  accepted hosts plus forwarded-host ignoring, and the exact 421 OpenAI body with JSON content type,
  no `Retry-After` and zero new mock requests; `Goal 0013a routing rejects process-wide credential
  overrides` asserts both non-whitespace override refusals exit 1 with the exact sentences.
  Its count thresholds are derived from the single Gate test TRX by `trx-counts --capture`; it has
  no per-goal capture step.
  Its evidence layout is `docs/evidence/0013a-multi-account-routing.md` plus `mutations/` (schema-2
  descriptors and red/green TRX logs), `probes/` (threshold and mutation-plan oracles, the pinned
  account-routing fixture generator and `check-generators`), and `count-thresholds.json`; no
  `evidence-clauses` receipt is used.
- Goal 0013b adds two smoke checks in `.harness/SmokeAccountRegistry.fs` (called once from `Smoke.fs`):
  `Goal 0013b single-account migration and GHE rejection` provisions one legacy credential with the
  published `auth`, migrates it at `start`, asserts the exact `accountRouting` config beside a preserved
  key, unchanged credential bytes, loopback/base/dedicated hosts 200 and unknown-host 421 with zero new
  mock requests, then asserts `start --ghe-domain` with routing exits 1 with the exact sentence;
  `Goal 0013b GHE auth stores normalized domain` runs `auth --account work --ghe-domain Company.GHE.com`
  through the loopback overrides and asserts the stored normalized `gheDomain` without a config key.
  Its count thresholds are derived from the single Gate test TRX by `trx-counts --capture`; it has
  no per-goal capture step. Platform gains
  `IOwnerOnlyFileStore.TryWriteAtomicallyIfAbsentAsync` and `IProcessLiveness`. Its evidence layout is
  `docs/evidence/0013b-account-registry-ghe.md` plus its directory with schema-2 mutation descriptors
  and red/green TRX logs, `probes/` (threshold and mutation-plan parsers, the pinned GHE oracle
  generator and `check-generators`), `count-thresholds.json`, base-red artifacts and the 21 mutation
  ids; R-SELFTEST has eight named cases and no `evidence-clauses` receipt is used.
- Goal 0016a adds three smoke checks in `.harness/SmokeObservability.fs` (called once from `Smoke.fs`
  after `SmokeAccountRegistry.run`): `Goal 0016a request activity and dashboard monitor API` sends S1,
  a malformed request and a Responses request and asserts correlation ids, the activity ring and the
  four monitor routes; `Goal 0016a CORS correlation and dashboard guard` exercises loopback/foreign
  preflights, protected paths, the 403 guard body/base headers and dashboard exclusion; `Goal 0016a
  dashboard redaction and projections` provisions a routed two-account home and asserts models,
  behaviour, public `/models` shape and redaction. Its count thresholds are derived from the single
  Gate test TRX by `trx-counts --capture`; it has no per-goal capture step. `ui-contract` belongs to
  0016c; 0016a adds no new guard.
- Goal 0016b adds two smoke checks in `.harness/SmokeDashboardAccounts.fs` (called once from
  `Smoke.fs` after `SmokeObservability.run`): `Goal 0016b account API mutations` provisions a
  routed two-account home through the published `auth`, asserts the accounts list (schemaVersion,
  base headers, `x-request-id`, redaction), default switch host selection, DELETE journal/credential
  removal and 421, bootstrap 409, and cross-origin/non-JSON mutation 403s; `Goal 0016b dashboard
  device-auth session` adds a pending session through the mock device flow, polls it to `succeeded`,
  serves the new hostname, removes it back to 421 and checks the unknown-session 404. Its count
  thresholds are derived from the single Gate test TRX by `trx-counts --capture`; it has no
  per-goal capture step. Its evidence layout is `docs/evidence/0016b-dashboard-account-api-contract.md` plus its
  directory with schema-2 mutation descriptors and red/green TRX logs, `probes/` (count-threshold
  and mutation-plan parsers, the pinned `account-cases.json` oracle generator and
  `check-generators`), `count-thresholds.json` and base-red artifacts.
- Goal 0016c adds `.harness/SmokeDashboardRefresh.fs` (called once from `Smoke.fs` after
  `SmokeDashboardAccounts.run`) with `Goal 0016c dashboard metadata refresh`, and
  `.harness/UiContract.fs` (`ui-contract [--check] [--dir <path>]`) with `ui-contract --check` in
  the `guards` group and the `ui-contract.drift` self-test. Its count thresholds are derived from the
  single Gate test TRX by `trx-counts --capture`; it has no per-goal capture step. Its evidence
  layout is `docs/evidence/0016c-dashboard-refresh-contract.md` plus its
  directory with schema-2 mutation descriptors and red/green TRX logs, `probes/` (count-threshold
  and mutation-plan parsers, `check-generators`, `fixtures.manifest.json` and
  `schemas.manifest.json`), `count-thresholds.json` and base-red artifacts.
- Goal 0019b adds two smoke checks in `.harness/SmokeM365.fs` (called once from `Smoke.fs` after
  `SmokeDashboardAccounts.run`, loaded after `SmokeDashboardAccounts.fs` and before `Smoke.fs` in
  `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx`): `Goal 0019b m365 config validation`
  asserts invalid `m365.authBackends` values (duplicate, unknown, empty, wrong type) exit 1 with
  `config.json m365 is invalid` without touching WAM on every RID; `Goal 0019b m365 routing gate
  and bind` (non-Windows RIDs; Windows omits it) starts `--upstream m365` with a non-loopback-looking
  `--host`, checks the loopback bind warning and no exposure warning, `GET /health` 200, `POST
  /v1/messages` 503 `M365 requires the Windows token broker` in Anthropic dialect, `POST /responses`
  503 in OpenAI dialect, and 400 refusals for `/responses/resp_1`, `/token` and `/usage`. Its count
  thresholds are derived from the single Gate test TRX by `trx-counts --capture`; it has no
  per-goal capture step.
- Goal 0019c adds `.harness/SmokeM365Dashboard.fs` (called once from `Smoke.fs` after
  `SmokeM365.run`, loaded after `SmokeM365.fs` and before `Smoke.fs` in
  `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx`) with `Goal 0019c m365 dashboard
  unregistered`: a GitHub mock start in a temp home, `GET /dashboard/api/m365` 200 with
  `registered:false`, default endpoint/built-ins and `modelCount:0`. Its count thresholds are
  derived from the single Gate test TRX by `trx-counts --capture`; it has no per-goal capture step.
  Its evidence layout is `docs/evidence/0019c-m365-dashboard-persistence.md` plus its directory with
  `count-thresholds.json`, `smoke-expected.json`, schema-2 mutation descriptors and class-scoped
  red/green TRX logs, and `probes/` (`parse-count-thresholds.ts`, `parse-mutation-plan.ts`,
  `check-generators.ts` and their manifests/extracted JSON); fixtures live in
  `tests/Ghcp.CodecTests/Fixtures/DashboardM365/`.
- Goal 0014a adds two smoke checks in `.harness/SmokeEmbeddingsImages.fs` (called once from `Smoke.fs`
  after `SmokeObservability.run`): `smoke-embeddings` posts a string-input embeddings request and
  asserts the raw response and normalized array upstream body; `smoke-images` starts its own mock,
  sets the image catalog through `/__mock/control` before starting ghcp, then asserts generation model
  admission/rewrite plus an unchanged omitted-model edit body on `/v1/images/edits`. Each case owns
  and stops its mock/ghcp pair. Its count thresholds are derived from the single Gate test TRX by
  `trx-counts --capture`; it has no per-goal capture step. Its evidence layout is
  `docs/evidence/0014a-embeddings-images.md` plus its directory with
  schema-2 mutation descriptors and class-scoped red/green TRX logs, `probes/` (three pinned oracle
  generators, `parse-count-thresholds`, `parse-mutation-plan`, `check-generators`), fixture manifests
  under `Fixtures/Embeddings`, `Fixtures/ImagesGenerations` and `Fixtures/ImagesEdits`,
  `count-thresholds.json`, `smoke-expected.json` and base-red artifacts under `artifacts/0014a/base/`.
- Goal 0015 adds three smoke checks in `.harness/SmokeResponsesEmulator.fs` (called once from
  `Smoke.fs`): `emulator-create-continuation-local-resources` (create, continuation expansion, local
  retrieve/input_items/delete/input_tokens), `emulator-stream-and-bridge-cells` (stream decoration and
  bridge/messages cells with `store:true`) and `emulator-default-off-passthrough` (default-off wire
  parity and 400 continuation). Its count thresholds are derived from the single Gate test TRX by
  `trx-counts --capture`; it has no per-goal capture step. Evidence root:
  `docs/evidence/0015-responses-emulator.md` and
  `docs/evidence/0015-responses-emulator/` (probes, fixtures manifest, 19 mutation pairs, smoke
  expectation). 0015 adds no new guard or self-test case.
- Goal 0014b adds two smoke checks in `.harness/SmokeDecisions.fs` (called once from `Smoke.fs` after
  `SmokeEmbeddingsImages.run`): `smoke-decisions-native` starts its own mock, sets the decisions catalog
  and scripted `/v1/decisions` answer through `/__mock/control` before starting ghcp, and asserts the
  native request placeholder names, restored client answer names and model; `smoke-systemone` does the
  same for `/v1/systemone` with model rewrite, verbatim state/question forwarding and echoed answers.
  Its count thresholds are derived from the single Gate test TRX by `trx-counts --capture`; it has
  no per-goal capture step.
  Its evidence layout is `docs/evidence/0014b-decisions-systemone.md` plus its directory with schema-2
  mutation descriptors and class-scoped red/green TRX logs, `probes/` (six pinned oracle generators,
  `parse-count-thresholds`, `parse-mutation-plan`, `check-generators`), fixture manifests under
  `Fixtures/Decisions` and `Fixtures/SystemOne`, `count-thresholds.json` and `smoke-expected.json`.
- `mock` publishes the mock binary and runs it with the remaining arguments in the foreground.
- Goal 0004c smoke adds two loopback cases: S1 succeeds over HTTPS only with the matching CA
  bundle, and succeeds over SOCKS5 with method 2 while the credentials remain absent from the
  ghcp console.
- fsion v0.2.0 is not installed on the implementation host, so only the `dotnet fsi build.fsx` path
  was exercised.
- `.harness/dotnet10-sdk.txt` is not in the 0001 tree: Goal 0002 owns it together with the
  `workflow-guard` that compares every `setup-dotnet` step against it, so 0001's `ci.yml` still
  installs `10.0.x`. The pin and the workflow edit land in one 0002 PR (landed: `10.0.405`).

## 0002 delivery notes

Registered checks are `build`, `format`, `harness-compile` (group `build`); `loc-guard`,
`naming-guard`, `platform-guard`, `slice-deps-guard`, `workflow-guard`, `filetype-guard`,
`lockfile-guard`, `secret-log-guard`, `secrets`, `self-test` (group `guards`); `test`, `test-aot`,
`smoke` (group `tests`). `GuardRegistry.fs` owns the guard-name -> findings dispatch, so the gate
check, the standalone `<guard>` command and the self-test fixture run share one rule implementation.

- `platform-guard` scans `*.cs` under `src/`, `tools/`, `tests/` and `bench/` on
  `CSharpDeclarations.codeOnly` text (comments and string/char literal text blanked, interpolation
  holes lexed as code, with offsets kept), so a keyword inside a literal never fires but code in an
  interpolation hole does, and findings keep the original line. OS checks are
  allowed only in `<area>/<Project>/Platform/...` (`src/Ghcp/Platform`, and the same shape at the
  other project roots), so a `Platform/` folder nested inside a feature is not a seam.
  `using static System.OperatingSystem` (or `...RuntimeInformation`) and the alias form
  `using Os = System.OperatingSystem;` are rejected outside that folder because they make
  `IsWindows()` invisible to the call pattern. Rule ids:
  `R9.os-check-outside-platform` (`OperatingSystem.Is*`, `RuntimeInformation.IsOSPlatform`,
  `.OSDescription`, `.OSArchitecture`, plus the static imports) and `R9.platform-directive`
  (`#if`/`#elif` naming `WINDOWS`, `LINUX`, `MACOS`, `OSX`, `IOS`, `TVOS`, `ANDROID`,
  `WINDOWS_UWP`). `.harness/` is build tooling and out of scope.
- `slice-deps-guard` reads `.harness/slice-dependencies.txt` (seeded from slice-map.md; rows
  `Consumer -> Dependency`, consumer `Any` matches every slice, a dependency may use one `*`
  prefix/suffix wildcard) and reports `SLICE.unlisted-dependency` for a `Ghcp.Features.<Folder>`
  reference with no matching row. A reference is any of a using directive, a fully qualified name,
  or the folder name itself as a qualifier (`Messages.AnthropicMessagesRequestDecoder` inside
  `namespace Ghcp.Features.ChatCompletions` resolves through the enclosing namespace). A
  `global using Ghcp.Features.<Folder>` anywhere under `src/` is always a finding: it hides the
  dependency at every use site and outside a slice there is no consumer to allowlist. `Kernel`,
  `Hosting` and `Platform` are outside the table; the guard scans `src/**/*.cs`.
- `workflow-guard` parses `.github/workflows/*.yml` with an indentation-aware line scanner (no YAML
  package), over `*.yml` and `*.yaml`, with keys unquoted before they are matched (so
  `"uses": actions/checkout@main` cannot hide): `WF.action-unpinned` (40-hex SHA plus `# vX.Y.Z`),
  `WF.permissions-missing` (top-level `permissions` must be a block granting `contents: read`;
  `contents: write` is allowed only in `release.yml`, and a scalar `write-all` fails; a job-level
  `permissions` block may grant no write scope outside that same per-workflow allowlist, because it
  replaces the workflow grant for that job), `WF.telemetry-env` (the workflow `env` block sets all
  four dotnet telemetry variables — `DOTNET_CLI_TELEMETRY_OPTOUT`, `TESTINGPLATFORM_TELEMETRY_OPTOUT`,
  `DOTNET_NOLOGO`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE` — to 1, and no job- or step-level `env` sets any
  of them to anything else, including through a one-line flow mapping such as `env: { DOTNET_NOLOGO: 0 }`),
  `WF.tier1-rids` (in `ci.yml` only:
  job id `tier1` matrix exactly win-x64/linux-x64/osx-arm64, so a future `bench.yml`/`release.yml`
  without that job is not a false positive) and `WF.setup-dotnet-pin` (every
  `actions/setup-dotnet` sets `global-json-file: global.json` and the exact `dotnet-version` from
  `.harness/dotnet10-sdk.txt`; a wildcard fails). Two rules keep a failed-only rerun working in
  `ci.yml` (section "Failed-only reruns"): `WF.artifact-rerun` (every artifact `name:`, upload or
  download, is a member of the module's attempt-stable registry) and `WF.capture-run` (every
  `GHCP_MOCK_CAPTURE_RUN` value is a member of the module's attempt-stable capture-run registry).
- `filetype-guard` runs over `git ls-files`: `FT.script` for `.sh/.ps1/.mjs/.cjs/.js`,
  `FT.generated-directory` for `bin`, `obj`, `node_modules`, `artifacts` segments and `ui/dist/`.
  Paths under `.harness/fixtures/` are exempt because those trees are guard data (a `fail` fixture
  must contain the file type the guard rejects); self-test passes them explicitly via
  `FileTypeGuard.scanPaths (Repo.treeFiles <fixture>)`, so the rule itself is unchanged.
- `lockfile-guard` requires a sibling `packages.lock.json` for every `*.csproj`/`*.fsproj`; every
  `nuget.config` in the tree (root or nested, any directory) must name exactly
  `https://api.nuget.org/v3/index.json`, and `ui/pnpm-lock.yaml` plus registry.npmjs.org are required
  once `ui/` exists; no `IL2`/`IL3` in `NoWarn`/`WarningsNotAsErrors`, and no
  `SuppressTrimAnalysisWarnings`/`IlcTreatWarningsAsErrors=false` anywhere, because AGENTS.md says IL
  warnings are never suppressed; `Ghcp.CodecTests` has no TestHost reference in its csproj or
  `packages.lock.json`, no `Directory.Build.props`/`.targets` above it adds one, and no project
  references `Ghcp.HostTests` (the other way TestHost used to reach the AOT suite).
- `secret-log-guard` locates `[LoggerMessage]` attributes and `.Log<Word>(` calls in code-only text,
  reads the literals inside their balanced span with `CSharpDeclarations.stringLiterals`, resolves a
  `const string X = "..."` used as `Message = X` (or `Message = Templates.X`, qualified) anywhere in
  the same project — the nearest directory holding a `.csproj` — and rejects a `{placeholder}` whose
  camel/Pascal words match token/tokens/authorization/bearer/password/prompt/body as whole words.
  The exemption is an explicit list of counter placeholders (`InputTokens`, `OutputTokens`,
  `PromptTokens`, `TokenCount`, `BodyBytes`), because no suffix rule separates `{InputTokens}` from
  `{AccessTokens}`; a new counter name is added to that list deliberately.
- `secrets` runs `gitleaks dir <root> --no-banner --redact`. The `guards` CI job installs gitleaks
  8.30.1 from the release tarball pinned by SHA-256 inside the workflow `run:` step (no script file).
  `.gitleaks.toml` extends the default rules and allowlists exactly the fake smoke credential
  `ghp_smoke_secret_0001`. A missing binary is SKIP locally and FAIL under `CI=true`; this host has
  gitleaks 8.30.1 on PATH, so the check runs for real locally.
- `format` is `dotnet format Ghcp.slnx --verify-no-changes`, in group `build` after `build`, so the
  restore it needs is already done.
- `test --aot` publishes `tests/Ghcp.CodecTests` with `PublishAot` for the host RID into
  `artifacts/aot-tests/<rid>/`, runs the binary, and compares `@total` and `@passed` from the JIT and AOT TRX counters,
  with zero failures. `Ghcp.CodecTests` declares `RuntimeIdentifiers` = the five shipped RIDs so the
  committed lock file carries every RID graph and the `--no-restore` publish works.
- `Ghcp.CodecTests` sets `GenerateTestingPlatformEntryPoint=false` and
  `GenerateTestingPlatformApplicationHelper=true`, so MSBuild emits the internal
  `MicrosoftTestingPlatformApplication.RunAsync` helper without a generated `Main`. The hand-written
  `CodecTestsProgram.Main` dispatches the test-only `--ghcp-child <mode>` to the child helpers
  (`smoke`, `cl8-control`, `cl8-call`, `load-decoy`) and otherwise awaits
  `MicrosoftTestingPlatformApplication.RunAsync(args)`. No `ghcp` CLI flag is added. JIT and AOT runs
  have the same CodecTests total; the child modes call `RestrictDllSearch`, `RegisterResolver` and
  `MsalRuntimeLoader` and report through stdout/exit code.
- `test --aot` and Goal 0012 filtered-count evidence require a completed, nonempty TRX run in
  which every test passed and `ResultSummary/Counters` agrees with the individual test results.
  A missing, malformed, or incomplete report fails rather than falling back to console output.
  `Gate.fs` and `TestEgress.fs` read the same TRX reports; the console-text readers are deleted.
  A failing `test-aot` prints the TRX `ErrorInfo/Message` of its first failed tests, and CI
  uploads the TRX directories unless the run was cancelled.
- Goal 0012 builds with `Microsoft.CodeAnalysis.BannedApiAnalyzers` (`RS0030` is an error), enforcing
  `TimeProvider`-based deadlines, clocks and waits in the product and explicit clock selection in
  CodecTests and HostTests. Retry waits use fake time. The published smoke exercises a replayed
  429 with identical request bytes, one-hop model fallback and the local rate limit using the
  mock's per-path FIFO response scripts.
- `bench micro [--filter <glob>] [--aot] [--job dry|short|default]` runs
  `dotnet run --project bench/Ghcp.Benchmarks -c Release -p:RestoreLockedMode=true -- ...`
  (`dry` -> BenchmarkDotNet `Dry`) with `DotNet.environment` (telemetry opt-outs and nologo), and
  keeps each run's raw JSON export under an owner-only `artifacts/bench-micro/<run-id>/` directory
  whose path it prints.
  `bench/Ghcp.Benchmarks` targets **net10.0** and compiles `src/Ghcp/Kernel/Sse/*.cs` directly
  instead of referencing `src/Ghcp`: BenchmarkDotNet 0.15.8 (the latest release) cannot drive its
  toolchain on a .NET 11 host (`GetRuntimeVersion not implemented for NotRecognized`). The pinned
  .NET 10 SDK supplies the same runtime and ref pack in CI. `bench micro --aot` (NativeAOT
  toolchain) passes `--runtimes nativeaot10.0` alongside the JIT run; 0022 lands it.
- `Ghcp.CodecTests` carries `SseFrameReader` fixtures (`tests/Ghcp.CodecTests/Fixtures/Sse/`):
  byte-exact LF and CRLF streams (CRLF kept by a `-text` `.gitattributes` rule), multi-line `data`,
  comments, unknown fields and a one-byte-at-a-time replay, with `<case>.expect.json` as the expected
  frame list. Four `eof-*` cases cover a stream that ends immediately after its last event with
  `\r\r`, `\n\n` and `\r\n\r\n`, plus one with no blank line at all, which must dispatch nothing: the
  caller passes `isFinalBlock: true` once at EOF so a pending trailing CR completes its line.

Self-test cases (324): loc (3), naming (8: R1-R5 plus the two new R7 checks), one `fail-*` fixture per
guard rule (including the 0002b egress, 0002c evidence-guard history/format, 0004c trust-guard
allowlist/lexer, and 0019a native-load/static-import and `Microsoft.Identity.*` package prefix
shapes), one `pass` tree per guard, tracked-file and binary-name cases, the dependency content and
CL-7 fixture cases (cache present, missing cache, CI-required, prefix, unsigned image, NativeInterop
NativeAOT binary), the evidence-guard fixture and history cases (133), the trust-guard fixture and
lexer cases (52), the scanner fixture suite (exact declaration sequence over 9 files), the
ANSI-tolerant test summary parse (3), the harness ref-pack, precheck-branch and
manifest rules (15), `bench compare` regression/stable/overlap/zero-GC with golden whole-output
renderings plus report determinism (9), readback of a load-client result larger than the capture
limit (1) and `build.fsx` <= 30 lines (1).

`naming-guard` also completes R7 this increment: a file under `tests/` that declares a `[Test]`
method must be named `<Subject>Tests` (`R7.test-class-name`), and a first-level folder under
`tests/<Project>/Fixtures/` must mirror a folder under `src/Ghcp/Features` or `src/Ghcp/Kernel`
(`R7.fixture-mirror`). Both are pinned by the `fail-test-class-name` / `fail-fixture-mirror` fixtures;
the real tree reports 0.

## 0004 smoke and mock coverage

Goal 0004 extends the published-binary smoke with a temporary `GHCP_HOME` and upstream URLs on the loopback mock:

- Start with a UTF-8 BOM in `config.json`, an invalid field and an unknown key. The BOM does not prevent parsing,
  and the invalid-field warning takes precedence over the unknown-key warning. Check the post-bind banner and a
  successful connection, `/health` fields, both `/models` and `/v1/models`, and loopback `/token` with status 200.
- Start with invalid `accountRouting` and, separately, a non-empty `gheDomain`. Each exits 1 and names its key.
- Enable `GHCP_USE_ENV_PROXY=1` and point `HTTP_PROXY` at the mock's `--connect-proxy` port. Chat S1 returns 200
  and the proxy log records the mock authority. With `NO_PROXY=127.0.0.1:<mock port>`, the proxy log stays empty.
- Hold an S2 stream, signal shutdown and release the stream. The client receives `data: [DONE]` and ghcp exits 0
  within 30 s. Linux and macOS exercise SIGINT and SIGTERM; Windows sends `CTRL_BREAK_EVENT` to a child in a new
  process group.

The mock serves a catalog at `GET /models` and quota data at `GET /copilot_internal/user`. `POST /__mock/control`
accepts `modelsStatus` and `usageStatus` to inject errors, and `modelsBody` and `usageBody` to override the raw
response body. `null` clears an override. `modelsDelayGate: true` holds the models response; `false` releases it.

## 0004b smoke and mock coverage

Every ghcp process the smoke starts runs with `GHCP_EDITOR_VERSION_URL` set to `off` or to the mock's
`GET /__mock/editor-version`, so no case fetches the default AUR URL. The mock serves PKGBUILD text with
`pkgver=1.999.888`; `POST /__mock/control` `editorVersionStatus` sets its status, and every captured request
line carries the request's `editor-version` value as `editorVersion`.

- With `GHCP_EDITOR_VERSION_URL` on the mock and `editorVersionLocalProbe:false`, chat S1 returns 200 and the
  captured token exchange and chat carry `editor-version: vscode/1.999.888`.
- With the remote probe `off` and a temp `package.json` under an injected `LOCALAPPDATA` (Windows) or a `0755`
  `code` script on an injected `PATH` (Unix), the captured chat carries `editor-version: vscode/9.8.7`.
- `ghcp check-usage` (GitHub token and API base on the mock, editor URL on the mock, local probe off) exits 0,
  prints the six quota lines from the mock fixture (premium 3/300, chat entitlement 0, completions 750/1000) and
  its own `/copilot_internal/user` request carries `editor-version: vscode/1.999.888`.
- Smoke waits for every mock listener it will connect to (the plain port plus `--tls-port` and
  `--connect-proxy`) before starting ghcp, and a readiness probe stops as soon as its child exits, naming the
  exit code and log path. `gate --json` adds a `lines` array to each check (`schema_version` stays 1), and the
  failure `detail` names failing smoke cases with their details and the failed test names.

## 0005 smoke and mock coverage

Goal 0005 moves `/chat/completions` (root and `/v1`) to the passthrough-patched tier. The published
binary smoke keeps the existing S1/S2 client-byte checks (the response projection is an identity on
the scenario bodies) and adds two checks per chat path:

- The mock-captured S1 upstream `/chat/completions` request, canonicalized (sorted keys, canonical
  numbers), equals `bench/scenarios/s1/upstream.chat.json`, which carries `copilot_cache_control`
  on the system and assistant messages. The expected file is oracle-derived and carries
  `upstream.chat.oracle.json` plus `upstream.chat.meta.json` under the section 7 integrity rule.
- The captured S1 headers report `x-initiator: agent` and `x-interaction-type:
  conversation-agent`. The mock capture records header values only for those two allowlisted,
  non-secret header names (`headerValues`); the token and authorization values are never captured.

The mock catalog gives `claude-opus-5.5` `capabilities.limits.max_output_tokens = 32000` for the
default `max_completion_tokens` path. The `deprecated-field-guard` row, its `self-test` cases and
the `bench micro` entry belong to
[0005b](../goals/0005b-deprecated-field-guard-bench-micro.md) under the pre-agreed cut line.

## 0006 smoke and mock coverage

Goal 0006 adds `POST /v1/messages` to the mock and extends the published-binary smoke:

- The mock serves `/v1/messages` with the same capture, error-injection and stream-gate machinery
  as `/chat/completions`: S3 (non-stream, 200 KB Claude Code-shaped request: 30 tools, 40 turns,
  cache_control + ttl, thinking blocks, one subagent marker) returns `s3/response.json`; S4
  (`stream: true`, same request shape) returns `s4/response.sse` (200 events). The catalog gains
  the capability flags for `claude-opus-5.5`, `claude-sonnet-4.5` (rejecting output-config quirk,
  `/v1/messages` + structured outputs), and `claude-haiku-4.5` (legacy haiku fallback target);
  `claude-sonnet-5` stays chat-only, so dated sonnet ids pin the pending 400. Capture header values
  allowlist adds `anthropic-beta` (non-secret) alongside `x-initiator` and `x-interaction-type`.
- Smoke posts S3 and S4 to `/v1/messages`: S3 returns the exact `response.json` bytes with
  `application/json`; S4 returns the exact `response.sse` bytes with `text/event-stream` and
  `Cache-Control: no-cache`. The canonicalized mock-captured upstream body equals
  `bench/scenarios/s3/upstream.messages.json` (S4 checked against its own fixture), and the captured
  headers report `x-initiator: agent`, no `anthropic-version` and no `copilot-vision-request`.
- `GET /v1/messages` returns `404` in the Anthropic dialect (`type:"error"`, `not_found_error`);
  `GET /v1/nope` returns `404` in the OpenAI dialect (`error.not_found_error`, no top-level type).
- The smoke banner/models expectations follow the new mock catalog: the haiku fallback prints
  `claude-haiku-4.5` (legacy catalog rule) and `/models` lists the fourth entry.
- Host `ErrorRouteTests` drives the route-level error cases through `ErrorDialect` fixtures;
  `MessagesParityTests` covers S3/S4, captures, headers, family routing and validation errors.

## 0008 smoke and mock coverage

Goal 0008 adds the Responses routes to the mock and extends the published-binary smoke:

- The mock serves `POST /responses` (S7 stream scenario plus non-stream JSON),
  `POST /responses/input_tokens`, `GET`/`DELETE /responses/{id}` and
  `GET /responses/{id}/input_items`, with capture, error injection, credential checks, TTFB and
  the stream gate. The catalog adds `gpt-4.1` and `grok-4.5` (`/responses`,
  `supports.reasoning_effort: ["low","medium","high"]`); `/models` lists the two new entries.
- Smoke posts S7 to `/v1/responses`: the canonicalized mock-captured upstream body equals
  `bench/scenarios/s7/upstream.responses.json`, the client SSE event list equals the stabilized
  `bench/scenarios/s7/response.client.sse`, headers report `x-initiator: agent`,
  `x-interaction-type: conversation-subagent`, task/session ids and no `openai-beta`; an unknown
  model returns the exact 400 body; `GET /v1/responses/resp_x?stream=true` returns the
  `unsupported_streaming_retrieve` 400.
- The deprecated-field guard's Responses list covers `*.out.responses.json`, S7 upstream, and
  captured `POST /responses` and `POST /responses/input_tokens` requests. Bodyless resource
  `GET` and `DELETE` captures are skipped.

## 0002b delivery notes: Test egress guard

Probe (2026-12-17, win-x64, SDK 11.0.101, JIT and NativeAOT, repo feature switches; Goal 0002b has
the full table):

- The `System.Net.*` EventSources emit nothing, because `EventSourceSupport=false`.
- The runtime `ActivitySource`s `Experimental.System.Net.Sockets` (`...Sockets.Connect`) and
  `Experimental.System.Net.NameResolution` (`...DnsLookup`) fire for every TCP, Unix and connected
  UDP connect (sync, async, APM, SAEA, SocketsHttpHandler) and for every `Dns.*` lookup.
- Stop tags: `network.peer.address`, `network.peer.port`, `network.transport`, `error.type`,
  `dns.question.name`. Start tags are empty, and `ActivityStarted` runs in the caller's
  `ExecutionContext`.
- An IP literal reaches `DnsLookup` only as a reverse (PTR) lookup.
- A connect still in flight at exit has a start and no stop. The start callback itself sees no tags,
  but the runtime sets the peer tags on the live activity right after it returns, so a `ProcessExit`
  sweep can classify an attempt whose stop never arrives.

Design:

- `tests/Ghcp.TestEgress` (AOT-compatible, `TUnit.Core` only) holds the `ActivityListener`
  detector, `EgressClassifier` and the TUnit hooks:
  - the session self-check fails with `egress detector blind` when a loopback connect is not seen;
  - the listener starts and stops a probe activity on its own source, so another listener cannot make the
    registration check pass, and a disposed listener is caught;
  - the session-end re-check repeats the probe, a loopback connect and a `localhost` lookup before
    writing the report, so a listener that goes blind part-way through a run still fails the session;
    the in-flight snapshot is read only after that re-check and inside the lock that seals the report,
    so an activity that starts in between is either classified or reported `pending`;
  - the re-check's own connect and lookup never enter the in-flight set: an `AsyncLocal` marker read
    in `ActivityStarted` identifies them (identity, not snapshot order), and they still count in the
    report counters;
  - the lifecycle entry points (`Start`, `SelfCheckAsync`, `DrainViolations`, `FinishSessionAsync`)
    are `internal`, and every recorded violation fails the session, so ending it early or overriding
    a test result cannot hide one;
  - a start after the seal is tracked, flagged as post-seal. The start callback runs before the
    runtime writes the peer tags, so its stop is classified inside the same lock that seals the
    report: an allowed peer is ignored, and a non-loopback peer prints the `EGRESS` line to stderr
    and calls `Environment.FailFast` naming the endpoint and "after session seal". A start whose stop
    never arrives is judged by the `ProcessExit` scan of the still-running flagged entries, which
    reads the same tags from the live activity; an entry whose target tag has not landed yet is
    unknown and fails with "after session seal, never completed". The process dies whatever the
    session-end path is doing, so it cannot exit 0 over a late attempt;
  - `[AfterEvery(Test)]` fails the test that made a violation. A test that calls the public hook from
    its body cannot drain its own violation: the drain requires TUnit's after-test result, which is
    null while the body runs, so the call throws before touching state and the framework's own hook
    still reports it;
  - `[After(TestSession)]` runs the pending rule, writes the report, then fails every violation the
    session recorded, drained or not, so a result override (`TestContext.Execution.OverrideResult`)
    or a test-owned after-hook cannot keep a violating test green. The hook takes TUnit's
    `TestSessionContext` and refuses unless that context is the ambient one and no test is current,
    so a test that awaits the public method from its body cannot seal the session early and leave a
    later attempt outside the report.

  Every test project references it (`egress-guard`). TUnit's source generator emits the hook
  registration into the referenced library's assembly and TUnit loads it under JIT and NativeAOT
  (the reports' `self_check: passed` prove both), so the planned `tests/Directory.Build.targets`
  fallback is not used. `EGRESS.detector-missing` still accepts that fallback, so a future TUnit
  change has a documented path.
- Allowed:
  - connects with `network.transport=unix`, or to a loopback peer (`IPAddress.IsLoopback`,
    including v4-mapped);
  - DNS for `localhost`, `*.localhost` and loopback IP literals.

  Everything else is a violation, including a failed or cancelled connect and any non-loopback
  literal lookup (PTR). There is no allowlist.
- Pending rule: activities still in flight 250 ms after session end are `pending` violations, with
  target `unknown, never completed` and the test from the start context. The wait is
  `WaitAsync(250 ms, TimeProvider)`, tested with `FakeTimeProvider`. The 250 ms and 5 s bounds are
  fail-closed infrastructure limits, not test sleeps. The canary proves the rule with a test-owned
  activity of the same source name that never stops (no packet). The snapshot is taken after the
  finalization self-check and under the same lock as the callbacks that feed it, so there is no
  window between the snapshot and the seal: a start before the seal is completed or pending, and a
  stop after it is classified from its own peer tags in `OnStopped`.
- Canary tests catch their expected connect exception and pass without a detector, so only the
  `[AfterEvery(Test)]` hook can fail them, and the failure reason contains the `EGRESS` line.
- Report: `$GHCP_TEST_EGRESS_DIR/<assembly>-<pid>.json` (`schema_version: 1`, including
  `pending_connects`, `blind`, `sealViolations` and `printed`), written before the session hook
  throws. `blind` is true only when the blindness path itself is taken (never derived from
  `self_check`), and `printed` records only the lines the detector actually wrote to
  `Console.Error`, at the write site. The canary compares `printed` to the case's expected lines by
  exact equality and checks a captured stderr line by whole-line equality. `test` and `test --aot`
  require exactly one report per suite, with `self_check: passed` and no violations, so enforcement
  does not depend on how TUnit treats a throwing hook. The written report is the pre-guard snapshot, so the
  exit code is the authority for anything after the seal: a non-loopback stop, and a post-seal start
  that is still running at exit, kill the process (fail-fast), while a loopback or unix peer is
  allowed.
- Telemetry: Microsoft.Testing.Platform telemetry runs in-process and would be flagged.
  - `DotNet.fs` and `ci.yml` set `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` next to
    `DOTNET_CLI_TELEMETRY_OPTOUT=1`, and `WF.telemetry-env` requires both.
  - A developer running `dotnet test` directly sets it too. A telemetry violation means the guard
    works; it is not a reason for an allowlist.
- Canary carve-out: `tests/Ghcp.TestEgress.Canary` (`[Explicit]`, selected per class by
  `test-egress`) is the only code allowed a non-loopback attempt. That attempt is a TCP SYN to
  TEST-NET-1 `192.0.2.1:9` with a 500 ms timeout. Its reverse-DNS case runs only in denied mode
  (`--expect-denied` or `GHCP_TEST_EGRESS_EXPECT_DENIED=1`, which the `egress-deny` step sets so
  `gate --group tests` runs the canary once).
  `test-egress` publishes the canary NativeAOT for the host RID into
  `artifacts/test-egress-canary/<rid>/` with `--no-restore` (the earlier locked solution restore
  placed the ILCompiler packs), runs each class JIT and AOT with a per-class report directory under
  `artifacts/test-egress/canary/<rid>/`, and judges 30 default cases (34 in denied mode): loopback
  clean, TEST-NET flagged/attributed/test-failed, pending flagged, report-on-failure, self-check,
  three tamper cases, and three post-seal cases: a reflection-disposed listener must fail with `egress
  detector blind` and `self_check: failed`; an early session end must still fail on the activity
  started through the finalization gate (the report carries it pending, the framework hook prints
  its `EGRESS` line, and the test that called the public hook itself fails); the lifecycle entry
  points must not be public. A foreground thread waits for the detector's one-shot seal signal (a
  canary-only reflection seam invoked right after the report is published, so no sleep and no
  filesystem change notification): a connect to `192.0.2.1:9` must kill the process with the
  `EGRESS` line and an "after session seal" fail-fast message, a loopback connect must exit 0 with
  a clean report and a marker proving the attempt ran, and a start that never stops must be killed
  at process exit with "after session seal, never completed". That last one, and the session-seal
  proof below, use a test-owned activity instead of a packet, so they hold on every RID and inside
  the namespace. The gate is a reflection-set one-shot `Func<Task>` the finalization
  self-check awaits, so the seal window is proved without a sleep. Two more cases cover the public
  session hook (awaiting it from a test body must refuse, and the test's later attempt must still be
  reported pending) and `TestContext.Execution.OverrideResult` (the test stays green and the session
  still fails on its violation). Denied mode adds `denied-fast` (every TEST-NET violation is
  `network_unreachable` under 1 s) and `reverse-dns-flagged`.
- Limits:
  - not seen: native code (P/Invoke, WinHTTP, WAM, msalruntime), QUIC/HTTP3 (msquic), child
    processes, unconnected UDP `SendTo`, foreign socket handles;
  - violations from work without a flowing `ExecutionContext` are `<no test context>` and still fail
    the run.
  - a post-seal start is judged from the tags the runtime puts on the live activity: at its stop, or
    at process exit when no stop arrives. An activity whose target tag has not landed by the time
    the exit scan runs is unknown and fails, so the scan is fail-closed; it cannot name a peer that
    the runtime never tagged.
  - in-process tampering: a test that can run arbitrary code can always subvert an in-process check
    (reflection can dispose the listener or call internal members, and an earlier listener can take
    the sampling, and a test-owned after-test hook can call the public hook in a finished phase).
    The session-end re-check, the internal lifecycle surface, the framework-context guard on both
    public hooks and the tamper canaries narrow it; the
    kernel-level `egress-deny` job is the backstop.

  The Linux `egress-deny` job backstops native code, QUIC and child processes. Windows-only native
  paths rely on their seams being faked in tests.
- `egress-deny` uses a network namespace, not iptables.
  - It captures uid, gid, `PATH`, `HOME` and `DOTNET_ROOT` before `sudo`, runs
    `sudo unshare --net`, brings `lo` up, then runs `setpriv --reuid/--regid --init-groups` back to
    the runner user with an explicit environment that includes `DOTNET_NOLOGO`,
    `DOTNET_SKIP_FIRST_TIME_EXPERIENCE` and both telemetry opt-outs.
  - The namespace has only `lo`. Connects fail with `ENETUNREACH`, and the `127.0.0.53` resolver
    stub is unreachable. The runner agent, which runs under the same uid, is untouched.
  - Restore and publish run beforehand, as the same user with the same `HOME`, so the implicit
    locked restore inside the namespace is an offline no-op.
  - `NuGetAudit=false` is set only inside the namespace. Audit stays on in the restore step and in
    every other job.
  - `WF.egress-deny-job` requires the job, `ubuntu-24.04`, no `continue-on-error`, `unshare --net`,
    `setpriv --reuid` and `gate --group tests`.

## 0002c delivery notes: Mutation evidence guard

- Layout (0002e): the table is in `docs/evidence/<goal>.md`, parsed with Markdig
  (`UsePipeTables`, `UsePreciseSourceLocation`) by the analyzer child, as are `docs/design.md` and
  the goal files (`Table`/`TableCell`, `LinkInline`, `AutolinkInline`, `LinkReferenceDefinition`,
  `HeadingBlock`).
  - Per mutation id under `docs/evidence/<goal>/mutations/`:
    `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`),
    `<id>.red.trx`/`<id>.green.trx` for TUnit, and `<id>.red.json`/`<id>.green.json` for harness
    self-test cases (`self-test --filter <case> --json <path>`).
  - Test runners pass `--report-trx --report-trx-filename <suite>.trx --results-directory
    artifacts/test-results/<check>/<suite>`; totals and per-test outcomes come from TRX via
    `XDocument`. JIT/AOT equality compares TRX `total`. A missing or unparsable TRX is a failure.
  - `v1` logs (`<id>.red.txt`/`<id>.green.txt`) are frozen by `docs/evidence/v1-manifest.json`
    (`{schema:1, files:{"<repo path>": "<sha256>"}}`). `MUT.v1-tampered` checks working-tree bytes
    and the HEAD blob, the latter as the exact blob bytes read from one `git cat-file --batch`
    session (never a UTF-8 decode and re-encode); `MUT.v1-new` rejects unlisted v1 logs;
    `MUT.v1-manifest` rejects a manifest that differs from its copy at the evidence base.
- Size: at most 256 KiB per file (`MUT.size`).
- Generated artifacts are not committed for new goals (owner decision 2026-12-28). `docs/evidence/`
  keeps the goal's evidence document, `count-thresholds.json` and hand-written probes/oracles; the
  per-mutation descriptor and red/green logs are produced locally or by CI and kept as run
  artifacts. A canonical row whose descriptor and both log files are all absent is an uncommitted
  plan entry, before and after the goal freezes: `MUT.log-missing` and `MUT.format` are not raised
  for it. As soon as any of the three files exists, the full strict checks below apply to the row.
  For an uncommitted red row, `MUT.mechanical-done-when` requires the mechanical Done-when: exact
  `## Done when` and `## Base-red proof`/`## Must-fail` headings in the evidence document, the
  goal file's `## Verification and mechanical Done-when` heading, the hand-written
  `probes/parse-mutation-plan.ts`, a valid `count-thresholds.json`, a TRX cite covered by a
  threshold class, and a non-empty code-span mutation coordinate. A fabricated red row without
  that machinery fails. Frozen goals with existing logs keep their committed logs
  and are checked exactly as before; frozen goals with no committed logs use the same uncommitted
  rule, so a newly merged goal does not turn main red.
- Table: `## Mutation proofs` with `| Id | Mutation | Test | Red log | Green log | Result |`.
  - The log cells link to `<goal>/mutations/<id>.{red,green}.{trx,json}` relative to the evidence
    file. Only these two columns may link mutation logs in non-legacy evidence.
  - `Test` holds `className + "." + testName` from TRX (the TUnit display name, including
    parameterized arguments), or `harness:<case>` for `self-test --json` logs, where `<case>` is the
    exact `name` of a case in that report; a case name may contain `/` segments. The log kind is the
    cell's own link extension (`.json` harness, `.trx` TUnit), so no cite text is split.
  - The `Mutation` cell carries the descriptor coordinate as one code span, `` `<path>:<line>` ``;
    `MUT.mutation-cell` requires that exact span, and no cell text is split into tokens.
  - `Result` is exactly `red`, `not run`, or `red; shared-signature: <id>` for one of the table's own
    mutation ids, compared whole; anything else is `MUT.not-run`.
  - A row without logs says `not run`.
- Rules: `MUT.log-missing`, `MUT.log-name`, `MUT.not-run`, `MUT.orphan-log`, `MUT.format` (schema),
  `MUT.single-change`, `MUT.mutation-cell`, `MUT.commit-unknown`, `MUT.old-text` (`git blame
  --porcelain -L <line>,<line> <commit> -- <path>` prints line `<line>` as data and it must equal
  `<old>` whole), `MUT.header-mismatch`, `MUT.test-name`,
  `MUT.red-not-failed`, `MUT.green-not-passed`, `MUT.duplicate-output` (sorted `(className,
  testName, outcome, ErrorInfo/Message)` signatures), `MUT.size`,
  `MUT.noncanonical-table`, `MUT.legacy-entry`, `MUT.lifecycle`, `MUT.base-unresolved`,
  `MUT.v1-tampered`, `MUT.v1-new`, `MUT.v1-manifest`. Each cite needs exactly one failed result in
  the red TRX/JSON and one passed result in the green TRX/JSON; `MUT.mechanical-done-when` guards
  uncommitted red rows as above. A shared signature requires
  explicit annotations on distinct, otherwise valid single-failure proofs in the same file; it is
  never admissible for a group run.
  - A harness case needs a nonempty unique `name` and a boolean `passed` (`MUT.format`); a case
    with `notRun: true` is neither a failure nor a pass. A green TRX must also be a completed
    clean run (`ResultSummary outcome="Completed"`, `failed=0`, `executed=passed`).
  - Log links are admitted per file: a canonical row's line number never admits a link in another
    evidence file.
- Frozen goals, listed in `.harness/evidence-frozen.txt` and read at `git merge-base HEAD <base>`,
  keep v1 logs and skip only their per-row descriptor checks; links and hashes are still checked.
  A frozen row is v1 exactly when both `.txt` logs are in `docs/evidence/v1-manifest.json`. Every
  other frozen row with any committed file is v2 and must cite `<id>.json` plus
  `<id>.{red,green}.{json,trx}` exactly, with the descriptor and both logs present
  (`MUT.log-name`/`MUT.log-missing`). A frozen v2 row with all three absent uses the uncommitted
  rule above, so freezing a goal without logs never fails on the merging push.
  - The base is `GHCP_EVIDENCE_BASE`, else `origin/main`, else `main`. CI sets it to the PR base SHA
    on `pull_request`, to `HEAD` (the squash commit) on push or dispatch on `main`, and to
    `origin/main` for other refs.
  - A stem added by the current branch is not frozen on its own PR run, and it is frozen from its
    squash commit on.
  - Bootstrap: when the base has no frozen file, which happens only on 0002c's PR, the head's stems
    that are merged at the base count as frozen.
  - A set but unresolvable `GHCP_EVIDENCE_BASE` is `MUT.base-unresolved`. An unset one with no `main`
    freezes nothing and prints `WARN`.
  - For a goal added after the 2026-12-28 decision, a missing descriptor/log triple never fails
    `evidence-guard` on a PR or after freeze; adding generated artifacts is optional. A PR does not
    need to regenerate committed logs for an open goal. CI still validates every artifact that is
    present (including committed frozen evidence), enforces the uncommitted-row mechanical check,
    and uploads test TRX, filtered counts, smoke and self-test artifacts for its run.
- Legacy: pre-format evidence files are listed per file in `.harness/evidence-legacy.json`
  (`{schema:1, entries:[{name, reason, rejected:[<rule id>]}]}`, read with STJ; 0002e migrated it from
  the two-field text list, whose reader needed `Microsoft.VisualBasic.FileIO.TextFieldParser`) and
  must not contain a canonical table. They are 0001, 0002, 0003, 0019 (non-canonical
  `| Mutation (log) | Run | ...` table), the m365 spike, and 0002b. 0002b's canonical table was
  rejected under `MUT.format` (short/dirty commit headers) and `MUT.commit-unknown` (pre-rebase SHAs
  with changed lines at HEAD), so its header was renamed to the legacy form
  `| Id | Mutation | Test | Red log | Green log | Result (pre-0002c) |` and its mutations were not
  re-run. Legacy mutation directories are excluded from the orphan and duplicate-output scans.
  Every legacy entry needs a reason and an already-merged file at the merge base. After bootstrap
  the list may shrink but cannot gain entries. At a base without the JSON list the closed baseline
  is the six-name bootstrap set; the `0004` admission exception reads the entry's `rejected` rule
  ids, never its reason text.
- Implementation: `EvidenceGuard.fs` reads tables and checks rows, `EvidenceResults.fs` holds the
  Markdown model, mutation descriptors, harness JSON results and v1 manifest readers,
  `TestTrx.fs` reads TRX with `XDocument`, and `EvidenceLifecycle.fs` resolves history, goal ids,
  status words and legacy admission. `git` runs only when `.git` exists at the scanned root.
  `self-test` materializes history fixtures in the OS temp dir (`pass`,
  `fail-old-text`, `fail-frozen-at-head-only`, `squash-history`, `bootstrap`, `evidence-base.*`)
  and deletes them afterwards. `workflow-guard` adds `WF.guards-full-history`: the `guards` job
  checks out with `fetch-depth: 0`, sets `GHCP_EVIDENCE_BASE` from
  `github.event.pull_request.base.sha` on PRs, and resolves `HEAD` (main push/dispatch) or
  `origin/main` (other refs) into `$GITHUB_ENV` within one `run:` block. The ref is passed via
  `env.REF`; the resolver script cannot interpolate a GitHub expression.
- Migration: 0004 merges first and keeps its canonical evidence. After rebase, re-run only
  rejected rows with a case-scoped TUnit filter. 0004b, 0004c and 0019a rebase after 0002c,
  consolidate log links in the canonical table, and re-run rows still rejected by the guard.
  The [goal contract](../../goals/0002c-mutation-evidence-guard.md#migrating-in-flight-goals)
  gives the order and the 0004 fallback.
- Limit: the guard proves each log is consistent, unique and anchored to a real line at a real
  commit, not that the log came from the stated command or that the run happened. Reviewers
  still re-run one row.

## 0005b delivery notes: deprecated-field guard and chat wire micro

`deprecated-field-guard` is registered in `GuardRegistry`, so the gate check, the standalone
command and the self-test fixtures share one scanner. `.harness/deprecated-fields.json` carries the
Chat list with the 2026-12-18 OpenAI reference fetch date on every entry and its action
(`upgrade`, `drop+count`, `400`) plus the Messages `output_format` -> `output_config.format`
upgrade row from canonical-ir.md section 4 (Anthropic Messages reference fetched 2026-12-17); the
Responses list stays empty until 0008, and an entry without an id, path or action fails the guard
instead of being skipped. The list is repository configuration and resolves from the harness
repository root (`Repo.repoRoot`), so a captures directory outside the repository still validates
against the real list and the self-test exercises it rather than a copy that can drift. Paths
support array wildcards (`messages[*].role`) and value predicates (the `role: "function"` rule);
entry `value`/`mapping` must be strings when present, rule ids must be unique, and malformed
wildcards (`[*]`, `messages[*][*]`, `messages[0].role`) are rejected. The rules list itself must
be a JSON object with unique property names. Expected-upstream fixtures, captured generative
request bodies and outer JSONL capture records must have JSON object roots with no duplicate
property names, compared with the product's decoded-string semantics (a lone surrogate escape
such as `\uD800` stays a key while identical duplicates still fail), and a captured request counts
toward coverage only after it passes those checks. An outer record string that STJ cannot decode
as UTF-16 is fixed-wording `DEPRECATED.capture-record` and scanning continues with the next line.
JSON parsing follows the product's 1024-level nesting limit so a valid deep tool schema is not
flagged, and diagnostics report only file, line and fixed wording (never a dynamic property name
or parser exception text). `--json <path>` writes the same result as `{scanned:int,
findings:[...]}` with `Utf8JsonWriter` in both fixture and captures mode.

- Fixture mode (`guards`) scans the git-tracked files matching `tests/**/Fixtures/**/<case>.out.<wire>.json`
  or `bench/scenarios/**/upstream.<wire>.json` strictly in its own directory shape, derives the
  wire from the file name and never scans a name containing `.oracle.`; untracked drafts and
  cross-directory names are ignored. Self-test fixture and temp trees pass an explicit file list.
  The pass fixture carries an oracle file with `max_tokens` whose name also declares its wire, so
  scanning an oracle instead of trusting the exclusion fails the case.
- Captures mode (`tests`, after `smoke`) takes the wire from the captured request path and ignores
  every non-generative endpoint, and scans only `requests-*.jsonl` files so sibling `proxy.jsonl`
  logs are ignored. Each gate run allocates a unique `artifacts/mock-captures/runs/<run-id>/`
  directory and passes its exact `test` and `smoke` directories to the producers and the scanner,
  so stale files from earlier runs, renamed suites or the captures root can neither fail the check
  nor mask missing coverage; standalone `deprecated-field-guard --captures <dir>` still scans the
  given directory recursively for `requests-*.jsonl`. The gate check and `self-test` share one
  `evaluateCaptureRun` entry point: it builds this run's `test` and `smoke` sources from the run
  directory, scans them and renders the verdict, failing a run directory missing either source
  (and unless both left at least one capture file and one counted upstream request). Tests that
  pass an explicit capture directory mirror every request into the run's `test/<suite>` directory
  through `MockUpstreamOptions.MirrorCaptureDirectory`, so test-owned temp captures still reach
  the gate scan. A malformed JSONL record is `DEPRECATED.capture-record` with file and line; a
  captured generative request whose body is missing, not JSON, not an object root or carries a
  duplicate property is `DEPRECATED.capture-body` at the same location (and is not counted): the
  guard could not prove it clean.
- Zero scanned files is `DEPRECATED.no-files` in either mode. `self-test` reports the five contract
  cases (`pass`, `fail-fixture` with `max_tokens`, `fail-fixture-messages` with `output_format`,
  `fail-capture` with `functions`, `fail-empty`), a planted fail case for each Chat and Messages
  rule (including nested message `function_call`, `role: "function"` and `output_format`), one
  fixture covering all four Responses rules, the explicit oracle-not-scanned case, the malformed-record case, the
  per-source captures coverage (missing `test` or `smoke` fails through `evaluateCaptureRun`) and
  scoped-source cases, the null-body, duplicate-key and duplicate-outer-record cases, the
  redacted-diagnostics, proxy-log-exclusion, fixture-rules-scope and >64-level deep-JSON cases,
  the lone-surrogate key/duplicate/outer-field cases, the captures-outside-the-repository
  list-resolution case, the temp-tree git environment isolation case (all `git rev-parse
  --local-env-vars` variables cleared for `git init`, `git add --all` and the guard CLI child,
  with an exported `GIT_INDEX_FILE` verified untouched) and the must-fail plant case (a temp copy
  of the tracked tree with `max_tokens` planted in one `*.out.chat.json`: the clean copy exits 0
  and the planted copy exits 1 with that file listed in the parsed `--json` output).

`bench micro` now reads BenchmarkDotNet's own allocation column from the JSON report each run
writes and enforces the two Goal 0005b thresholds (`micro.s1-request-allocation`,
`micro.s2-chunk-allocation`), rejecting negative readings. `--job short` is forwarded to
BenchmarkDotNet as `short`; the previous `ShortRun` spelling was rejected by its job parser. A
`--job dry` run reports the numbers without enforcing the allocation thresholds, but a selected
benchmark failure, missing threshold row or non-zero benchmark exit still fails. A `--filter`
that matches no benchmark at all (empty report) fails with `micro.filter-empty`; a filter selecting
only non-threshold benchmarks passes with both threshold rows `SKIP <case> (filtered out)` unless
a selected benchmark fails, and a partial filter prints `SKIP` for the omitted threshold row and
judges the selected one.

## Goal lifecycle (from 0002c)

The PR that merges a goal must, in the same squash commit:

1. set the goal file's `Status:` to `Done`;
2. set its row in the `docs/design.md` goal table to `Done`;
3. append its stem to `.harness/evidence-frozen.txt`.

Goal-template contract (owner decision 2026-12-28): every goal keeps a mechanical Done-when with
command-based thresholds and at least one must-fail test (base-red or a planted fail case); that
requirement is the acceptance gate, not committed generated logs. The goal's evidence document,
`count-thresholds.json` and hand-written probes/oracles stay in `docs/evidence/`, while mutation
descriptors and red/green logs are local or CI artifacts and are not committed for new goals.
Already-merged frozen evidence and its logs stay untouched. A PR for an open goal does not need to
regenerate committed logs; CI validates any artifacts that are present and derives all filtered
counts from the single Gate test TRX. An uncommitted evidence row is accepted only when
`evidence-guard` can see the mechanical Done-when machinery: the evidence `## Done when` and
`## Base-red proof`/`## Must-fail` headings, the goal's mechanical Done-when heading, its
`probes/parse-mutation-plan.ts`, a valid `count-thresholds.json` covering the cited test class, and
a non-empty source coordinate. Freezing
the goal on the merging push does not require committed logs.

Every goal PR's squash title is `<type>: Goal NNNN <title> (#N)`; `evidence-guard` derives merged goals from it.
Only the PR that delivers goal NNNN uses `Goal NNNN` after the type; other PRs refer to goals in lower case (`docs: revise goal 0004 ...`). `NNNN` includes a letter suffix (`0002b`, `0019a`). The push run prints `WARN` when the head adds a stem to the frozen list and no first-parent subject names it.

The canonical goal file starts with an H1 title, a blank line and a top-level paragraph beginning
with `Status:`. `scrape-guard` recognizes ATX and Setext H1 headings. The status word is read from
the Markdig parse the analyzer child returns: `ScrapeChecks.readGoalStatus` is the one binding that
applies `GoalStatus.firstWord` to the paragraph's literal, and `EvidenceLifecycle` consumes the
resulting `statusWord` field. A note may follow the word, separated by whitespace; punctuation
attached to a status word is invalid. Each goal-table `Status` cell's first word is extracted the
same way through `ScrapeChecks.readGoalStatus` (`GoalStatus.firstWord` on the cell literal), so a
trailing note after whitespace (such as `Done (PR #17)`) is allowed while attached punctuation or
wrong case (`done`) fails `MUT.lifecycle`. `MUT.lifecycle` also fails when the goal file, goal table
and frozen list disagree about `Done`, or when a merged goal is not `Done` in all three.
A goal is merged when the first-parent history of the merge base (the same merge base as the frozen
list) has a squash subject parsed by `SquashTitle.parse` (`git log --first-parent --format=%s` read
through `LineText.lines`) whose `<type>:` is in the closed conventional set and whose `<id>` matches
a goal id present at the merge base (`EvidenceLifecycle.stemId` on `git ls-tree -r -z --name-only`).
0002c backfills every merged goal at its base: `0001`, `0002`, `0003`, `0019`, plus `0002b` once it
lands; the 0002c merging PR also flips 0002c itself to `Done` and appends its stem.

## `.harness/` modules

| Module | Role |
|---|---|
| `All.fsx` | `#load` manifest in dependency order; `build.fsx` loads only this file, so the dispatcher stays at 15 lines |
| `Output.fs` | human + `--json` (`schema_version: 1`) result rendering |
| `Proc.fs` | argv-only child processes, bounded output capture, timeout + tree kill, free port + readiness probes |
| `Repo.fs` | repo root discovery from `__SOURCE_DIRECTORY__`, HEAD/short SHA/dirty state, line counting, `git` query helper, tracked files, tree walk |
| `Host.fs` | host RID, executable suffix, machine/OS labels, logical core count |
| `DotNet.fs` | build/test/publish/format, the AOT codec-test publish, locked restore, telemetry off |
| `MsBuild.fs` | `-nr:false` / `UseSharedCompilation=false` / env guards for child `dotnet` calls |
| `CSharpDeclarations.fs` | C# lexer + brace-depth-aware declaration extraction (slice-map.md), plus `codeOnly` and `stringLiterals` for the guards; interpolation holes in `$"..."`, `@$"..."`/`$@"..."` and raw `$`-prefixed strings are lexed as code |
| `GuardRegistry.fs` | guard name -> findings dispatch shared by the gate check, the standalone `<guard>` command and the self-test fixtures |
| `LocGuard.fs`, `NamingGuard.fs`, `PlatformGuard.fs`, `SliceDepsGuard.fs`, `WorkflowGuard.fs`, `FileTypeGuard.fs`, `LockfileGuard.fs`, `SecretLogGuard.fs`, `TrustGuard.fs`, `Secrets.fs` | guards (one file each) plus the gitleaks runner |
| `HarnessCompile.fs` | net10.0 harness build, SDK pin/ref-pack consistency, ref-pack-download ban |
| `AotTests.fs` | NativeAOT codec-test publish, run and JIT/AOT count comparison |
| `SmokeSupport.fs` | shared smoke helpers: child processes, mock control, HTTP checks and config ACLs |
| `Smoke.fs` | AOT binary smoke runner, including Goal 0019a M365 status/install/token CLI checks |
| `SmokeChat.fs` | Goal 0005/0006 smoke helpers: captured upstream chat/Messages request readback, canonical JSON comparison and S1/S3/S4 upstream-shape assertions |
| `SmokeAccountRouting.fs` | Goal 0013a smoke checks: routed hostname selection/421 and process-wide credential override refusals |
| `BenchBaseline.fs`, `BenchJson.fs`, `BenchProcesses.fs`, `BenchEquivalence.fs`, `BenchStatistics.fs`, `BenchMacro.fs`, `BenchColdStart.fs`, `BenchSize.fs`, `BenchCompare.fs`, `BenchReport.fs`, `BenchMicro.fs` | ghc-proxy pin/install; canonical JSON/SSE/bytes compare; rule-3 isolation, process orchestration, runtime-stats/GC/RSS/CPU; known-deltas validation and M1-M5 macro matrix; M6 cold start; M7 size; bootstrap CIs/floors/ratio CIs; `bench compare`; deterministic measured-vs-predicted report; `bench micro` (JIT + NativeAOT `--aot`) |
| `TestEgress.fs`, `EgressGuard.fs` | canary run + egress report evaluation, the detector-reference guard (0002b) |
| `EvidenceGuard.fs` | mutation evidence table and row checks over Markdig, TRX/JSON and descriptor data, plus the v1 hash freeze (0002c, 0002e) |
| `EvidenceMechanical.fs` | uncommitted-row mechanical Done-when checks: Done-when sections, must-fail/base-red proof, threshold-covered test cites and real source coordinates (`MUT.mechanical-done-when`) |
| `EvidenceLifecycle.fs` | evidence merge base, merged-goal selection, frozen goals, legacy JSON admission, goal-id stems and lifecycle (0002c, 0002e) |
| `EvidenceResults.fs` | TRX endpoints through `TestTrx.fs`, harness JSON results, mutation descriptors, Markdown model (cells carry their code spans and status word) and v1 manifest readers (0002e) |
| `TestTrx.fs` | XDocument TRX reader: counters, per-test outcomes and duplicate-output signatures (0002e) |
| `Gate.fs` | check registry, groups, statuses `PASS/FAIL/SKIP` |
| `HostTypes.fs` | shared `HostFinding` / `HostIdentity` / JSON reader types |
| `AnalyzerHostSupport.fs` | MSBuild query, project graph, file plans, evaluated properties/items and restore cache |
| `RoslynSupport.fs` | shared `latest < supported` language-version comparison |
| `FilterOutcome.fs` | zero-match filter message/exit policy |
| `FixtureFamilies.fs` | one analyzer-host request per self-test fixture family, findings keyed by tree |
| `SelfTestMore.fs`, `SelfTestScrape.fs`, `SelfTestHost.fs`, `SelfTestTrust.fs`, `SelfTestEvidence.fs` | self-test case modules |
| `Cli.fs` | argument parsing and dispatch; `runInProcess` dispatches one command inside the running process so a self-test case needs no second harness script compilation |
| `ConsoleCapture.fs` | serialized `Console.Out`/`Console.Error` capture around an in-process CLI command |

Later goals add `UiContract.fs` (0016c), `Ui.fs`/`UiE2e.fs` (0017a/0017b), `DeprecatedFieldGuard.fs` (0005) and the
0022 benchmark modules `BenchBaseline.fs`, `BenchJson.fs`, `BenchProcesses.fs`, `BenchEquivalence.fs`,
`BenchMacro.fs`, `BenchColdStart.fs`, `BenchSize.fs`, `BenchReport.fs`, with `MockTlsFront` and
`MockEventStamper` in `tools/Ghcp.MockUpstream`.

`.harness/Ghcp.Harness.fsproj` targets **net10.0** (D13), so harness code provably compiles for
fsion's net10.0 daemon. It lists the same files in the same order as `All.fsx`, and the gate compiles it with
`TreatWarningsAsErrors`. It also pins `<LangVersion>10.0</LangVersion>` and `<Nullable>disable</Nullable>`
and references `FSharp.Core` **10.1.404** (the version that ships with the pinned .NET 10 SDK's F# 10),
because fsion's daemon runs F# 10 with nullness off: inheriting `LangVersion latest` and
`FSharp.Core 11` would let an F# 11-only feature pass the compile proof and fail in the daemon. The .NET 11 SDK pinned by `global.json` builds it using the .NET 10
targeting pack installed next to it. Every CI job therefore runs `actions/setup-dotnet` with both
`global-json-file: global.json` and `dotnet-version: <exact 10.0.Nxx>`, which installs both SDKs
into the same root. The exact version lives in `.harness/dotnet10-sdk.txt` and is chosen so its
`Microsoft.NETCore.App.Ref` patch is the one the pinned .NET 11 SDK expects for `net10.0`, so no
ref-pack download happens (ref packs are `PackageDownload`s and are not in lockfiles, which is why
the SDK is pinned instead). Bumping `global.json` bumps this file in the same PR. The project still
restores `FSharp.Core` from nuget.org (explicit `PackageReference` with
`DisableImplicitFSharpCoreReference=true`, version pinned in `Directory.Packages.props`). It
inherits the root
`Directory.Build.props`/`Directory.Packages.props` (central versions, `RestorePackagesWithLockFile`,
locked restore in CI) but overrides `TargetFramework` and sets `IsAotCompatible=false`. Its
`.harness/packages.lock.json` is committed and covered by `lockfile-guard`, so a surprise restore
fails `harness-compile` with a lockfile diff rather than drifting. Locally, the
`net10.0` build needs a .NET 10 targeting pack (installed by that SDK); for fsion the SDK is present
anyway. Under `CI=true` a host without the pinned SDK fails instead of passing: every CI job installs
it, so a green CI job whose `setup-dotnet` forgot the pin must not slip through (self-test case
`harness-compile.precheck-ci-requires-pin`). Locally without `CI=true` the same fact is a pass with
the note in the check detail. `harness-compile` never SKIPs: it requires the pin file to parse, requires the selecting
SDK's expected `Microsoft.NETCore.App.Ref` to exist, requires the pinned SDK's expectation to equal
the selecting SDK's when the pin is installed, builds the project with `-warnaserror` and locked
restore, and fails if `.harness/obj/project.assets.json` records a `Microsoft.NETCore.App.Ref`
`downloadDependencies` entry (a `PackageDownload` is never in the lock file). A `global.json` bump
without a matching pin therefore fails on the missing pack or on the pin mismatch. Pin: **10.0.405**
(`.harness/dotnet10-sdk.txt`), the .NET 10 SDK that ships `Microsoft.NETCore.App.Ref` 10.0.16, the
ref pack the pinned .NET 11.0.101 SDK expects. It also fails when `.harness/All.fsx` and
`.harness/Ghcp.Harness.fsproj` do not list the same files, so the compile proof cannot drift from
the script manifest (self-test case `harness-compile.manifest-drift`).

## LOC ratchet (`loc-guard`)

- Scope: `Repo.enumerateSourceFiles` walks the working tree for `*.cs`, `*.fs`, `*.fsx`, `*.ts`,
  `*.svelte`, `*.css` files. Untracked files count too, deliberately stricter than a tracked-only
  check.
- Exempt: `*.g.cs`, `*.generated.ts`, `**/obj/**`, `**/bin/**`, `node_modules`, lockfiles,
  `bench/scenarios/**` and `tests/**/Fixtures/**` (data), `ui/dist/**`.
- Rule 1: no hand-written file exceeds **1,000** lines (hard cap, no waivers).
- Rule 2 (ratchet): files above 800 lines are recorded in `.harness/loc-ratchet.txt`
  (`path<TAB>lines`); a listed file may shrink but not grow; a file newly crossing 800 fails until
  added in the same PR; stale entries fail.

## Platform tiers

| Tier | RID | Runner | Per-PR CI | Blocking |
|---|---|---|---|---|
| 1 | win-x64 (Windows 11 target; CI on windows-latest, same NT 10 family) | `windows-latest` | build, test (JIT + `--aot`), publish, smoke `--require-ui` | yes |
| 1 | linux-x64 | `ubuntu-latest` | build, test (JIT + `--aot`), publish, smoke `--require-ui`, full guards | yes |
| 1 | osx-arm64 | `macos-latest` (arm64) | temporarily disabled | Live ruleset must not require this check while disabled |
| 2 | linux-arm64 | `ubuntu-24.04-arm` | publish + smoke | no (`continue-on-error`) |
| 2 | win-arm64 | `windows-11-arm` | publish + smoke | no (`continue-on-error`) |

No osx-x64. Tier 2 stays only while it is free: same code, no platform branches, no design work. If
a tier-2 job needs real effort (a runner unavailable to the repo's plan, a toolchain gap), it is
removed and the reason recorded here. NativeAOT does not cross-OS compile, so every RID publishes on
its own OS runner.

## CI workflows

All workflows: `permissions: contents: read` (release adds `contents: write`), env
`DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` (Microsoft.Testing.Platform
ships its own telemetry extension), `DOTNET_NOLOGO=1`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1`,
actions pinned by full SHA (`actions/checkout`, `actions/setup-dotnet` reading `global.json` plus the exact .NET 10 SDK from `.harness/dotnet10-sdk.txt` for the harness,
`pnpm/action-setup`, `actions/setup-node`, `actions/upload-artifact`, `actions/download-artifact`,
`actions/cache`), no secrets except `GITHUB_TOKEN` in release, `concurrency` cancels superseded runs.

| Workflow | Trigger | Jobs |
|---|---|---|
| `ci.yml` | push to `main`, PRs, `workflow_dispatch` (also used for `mut/*` mutation runs) | `scope` (path filter: PR self-tests only when `.harness/**`, workflows or guarded configs change; always on push/dispatch); `guards` job id is the core check (`gate --group guards --skip self-test --skip scrape-guard --json`), split with `guards-scrape`, `guards-selftest`, `guards-selftest-win` (Windows cache-backed `dependency-guard.CL-7.*` cases) and `guards-cli`; the stable required check `guards` aggregates them. Tier 1 runs parallel `tier1-build`, `tier1-format`, `tier1-scan`, `tier1-publish`, `tier1-test`, `tier1-aot`, `tier1-smoke` and `tier1-captures` jobs per `{windows-latest/win-x64, ubuntu-latest/linux-x64}` that share the NuGet cache and attempt-stable build/publish artifacts, and every artifact consumer rebuilds when this attempt has no artifact (section "Failed-only reruns"); `tier1-test` derives all per-goal filtered counts from one Gate TRX. The stable required names `windows-latest / win-x64` and `ubuntu-latest / linux-x64` are aggregate `tier1` jobs; `ui` (ubuntu: `build.fsx ui` + `ui-contract --check`, uploads `artifacts/ui`; from 0017a) runs before tier1; the non-ruleset-required `ui-e2e` job (from 0017b, `needs: [ui]`, no artifact download because `ui-e2e` rebuilds and republishes itself, uploads `ui-e2e-main` with results.json + 10 screenshots) runs Playwright in both themes and tier1 jobs download `artifacts/ui` (once it exists), with `smoke --require-ui` (from 0017a) and `dependency-guard --binaries` (from 0019; windows runs `msalruntime-fetch` before `gate --group tests` from 0019a); `guards` checks out with `fetch-depth: 0` and sets `GHCP_EVIDENCE_BASE` (from 0002c); `egress-deny` runs independently on ubuntu-24.04 (from 0002b): restore + publish with network, then `gate --group tests --no-publish` with `GHCP_TEST_EGRESS_EXPECT_DENIED=1` inside `sudo unshare --net` (only `lo` up) as the runner user via `setpriv`; `tier2` keeps publish + smoke with `continue-on-error: true`; `ui-e2e` (ubuntu, from 0017b): runs `build.fsx ui` and publishes fresh linux-x64 ghcp + mock with that manifest (no artifact download), then Playwright against that binary, both themes, screenshots as artifacts. |
| `bench.yml` | `workflow_dispatch` (scenario, target, concurrency, duration, warmup_seconds, repetitions, cold_runs; defaults all / all / 1,32 / 5 / 2 / 1 / 5) | ubuntu-latest with pinned checkout, setup-dotnet 10.0.405, setup-node 26 and setup-bun: baseline-setup, equivalence all, macro (inputs, `--no-publish`), cold-start (inputs, `--no-publish`), size, report; uploads `bench/results/*.json` + `docs/perf/report.md` |
| `release.yml` (0021b) | tag `v*` only | top `contents: read`, write only in the final `release` job; `guards` gate; conditional `ui` job/artifact (0017); tier-1 matrix equal to enabled CI RIDs: rebuild + gate, publish, `dependency-guard --binaries`, smoke, `release-assets`, staged archive re-guard, upload archive; tier-2 matrix (`continue-on-error`) same package/smoke/guard/upload; final job downloads/re-verifies/extracts archives, runs `dependency-guard --binaries`, writes sorted `SHA256SUMS` via `release-checksums`, creates a published GitHub release with `THIRD_PARTY_NOTICES.md` inside each archive and `GITHUB_TOKEN` |
| `corpus-capture.yml` (0007b) | `workflow_dispatch` only (`cli-version`, required, no default) | `install` (network on: `npm install --ignore-scripts` of the pinned CLI, `cli-install.json`, uploads `corpus-capture-cli` = `cli.tar` + `cli-install.json`) -> `capture` (`needs: install`: restores the prefix, builds the mock, then runs `build.fsx corpus-capture` under `unshare --net` + `setpriv` as a non-root user; uploads `corpus-capture-redacted` and `corpus-capture-log`) |

In `ci.yml` (2026-12-29 review hardening): the required `guards`, `windows-latest / win-x64`
and `ubuntu-latest / linux-x64` aggregates run with `if: always()` and fail unless every needed
job result is `success`; both RID aggregates also need `guards`, so a failed or skipped guard
sub-job cannot make a required check green. `scope` also treats `*.csproj`, `packages.lock.json`
and `bench/results/**` as self-test inputs. `guards-selftest-win` runs the Windows-specific cases
(`dependency-guard.CL-7.*`, `corpus-capture.stdout-to-file`, `scrape.process-published-ghcp`) and
both CLI process checks, while Ubuntu keeps the full self-test and its CLI checks.

Self-test cases that exercise the CLI itself (`cli.blank-filter`, `cli.zero-match-filter`,
`deprecated-field-guard.must-fail-plant`) call `Cli.runInProcess` with the tree they must read
instead of spawning `dotnet fsi build.fsx` again:
the outer `self-test` invocation has already compiled the harness and holds the analyzer servers,
so a nested run would only repeat that work inside the same check. They run in the isolated serial
group because they capture the process console, `cli.blank-filter` reads an empty temp tree, and
`cli.zero-match-filter` keeps one child `dotnet fsi build.fsx` run as the end-to-end proof that a
script invocation reaches the CLI, the zero-match policy and the caller's exit code;
`deprecated-field-guard.temp-tree-git-env-isolated` keeps the same proof for that guard.

### Failed-only reruns (2026-12-29)

`gh run rerun --failed` is the cheap way to re-test one flaky job, so it must succeed. What GitHub
does with it, measured on run [52376479048](https://github.com/wxxb789/ghcp/actions/runs/52376479048)
(5 attempts, 2026-12-28) and on PR #67's run 52417954036 (2 attempts, 2026-12-29):

- attempts 2 and 4 were failed-only reruns: `tier1-test-tests (windows-latest, win-x64)` executed
  again (20:35:27, 21:00:38) together with the `tier1` aggregates that depend on it, while
  `tier1-build` kept its attempt-1 timestamps (20:12:52-20:19:20) and its `success` conclusion;
- that attempt-2 failure is a name mismatch, not a missing artifact: attempt 1 had uploaded
  `build-win-x64-1` and the download asked for `build-win-x64-2`. Artifacts are kept per attempt and
  a rerun reads the copy an earlier attempt uploaded: run 52417954036's attempt 2 downloaded the
  `build-win-x64` and `publish-win-x64` artifacts created in attempt 1 (00:41:42 and 00:39:22), so
  the skipped producers never had to rerun, and a stable name re-uploaded in a later attempt
  coexists with its earlier copy (`test-trx-win-x64-test` is listed twice, from attempt 1's 00:52:09
  and attempt 2's 01:03:52);
- a job skipped because a dependency failed (such as `tier1-captures`) is re-executed by a
  failed-only rerun; a job that succeeded is not.

Two names therefore have to be attempt-independent, and `WF.artifact-rerun`/`WF.capture-run` (section
"0002 delivery notes") keep them registered:

- Artifact names (`build-<rid>`, `publish-<rid>`, `test-trx-<rid>-test`, `smoke-captures-<rid>`,
  `test-egress-<job>`, ...) carry no `github.run_attempt`. The producer job that a failed-only rerun
  skips keeps serving its artifact under that name, and an attempt suffix asks for a name no attempt
  ever uploaded.
- `GHCP_MOCK_CAPTURE_RUN` is `<run-id>-<rid>`, without the attempt, because it names a *directory
  inside* the artifact: the capture guard job must read the directory the producing jobs wrote, and
  an attempt suffix pointed it at an empty directory even when the download succeeded.

Retention is unchanged, so a rerun after the artifacts expire (7 days) still needs a full rerun.

`corpus-capture.yml` lands on `main` as a precursor before Goal 0007b: GitHub offers
`workflow_dispatch` only for workflows on the default branch, and a run dispatched with `ref:
<goal branch>` takes both the workflow file and `build.fsx` from that branch. The precursor's
`capture` job therefore calls a `corpus-capture` command that does not exist on `main` yet.

The capture mock (`--messages-script <file>`) lists exactly two request shapes: `POST` to
`/v1/messages` or `/v1/messages/count_tokens`, and the root reachability probe `GET /` or `HEAD /` whose raw
target is exactly `/` and which carries no query string (Kestrel removes dot-segments before `Path.Value`, so
`GET /./` and `HEAD /x/..` stay unlisted), which is answered `200` with an empty `text/plain` body, counted per method
into `ignored.json`, and never written to the capture JSONL, so it never enters the corpus or the unique-body
minimums (operator decisions: blocker (a), and 2026-12-24 for `HEAD /`, which the pinned CLI sends). Every
other request — `HEAD /x`, `GET /x`, `POST /`, `GET /?x=1`, `HEAD /?x=1`, `GET //`, `GET /./`, `HEAD /x/..`, `get /`,
`GET /v1/models`, a non-`POST` to a served path — is answered `404` and recorded with `served: false`,
which aborts the capture. Only the operator can add a listed request.

In 0001 `ci.yml` contains `guards`, `tier1` and `tier2` only. `tier1` runs `gate --group build`,
`publish` once, then `gate --group tests --no-publish` (JIT tests plus the smoke check on the binaries
`publish` just linked), and uploads `artifacts/publish/<rid>/ghcp*`. `tier2` runs `publish` and
`smoke --no-publish` with `continue-on-error: true`. Each job therefore AOT-links once and smokes once.
`test --aot`, `smoke --require-ui`, the `ui`/`ui-e2e` jobs and `bench.yml` arrive with the goals that
own them.

In 0002 every job's `actions/setup-dotnet` step pins `dotnet-version: 10.0.405` (the value in
`.harness/dotnet10-sdk.txt`) next to `global-json-file: global.json`, so the net10.0 ref pack the
harness needs is installed once per job. The `guards` job installs gitleaks 8.30.1 (tarball pinned by
SHA-256) before `gate --group guards --json`, so `secrets` runs there instead of SKIPping. `tier1`
runs `gate --group build`, `publish`, `gate --group tests --no-publish` (now including `test-aot`)
and `bench micro --job dry` (BenchmarkDotNet `Dry`: compile + one invocation per benchmark, no
assertions). `tier2` keeps `publish` + `smoke --no-publish`.

From 0002c the `guards` job checks out full history (`fetch-depth: 0`) and resolves
`GHCP_EVIDENCE_BASE`: `github.event.pull_request.base.sha` on `pull_request`, `HEAD` (the squash
commit, the freeze point) on push/workflow_dispatch on `main`, and `origin/main` on
workflow_dispatch of another ref. `WF.guards-full-history` requires both the full-history checkout
and the per-event base resolution.

For the analyzer host, the restore preflight checks all configuration/RID cells and retains the
approved portable Debug graph for the complete analyzer input set. NuGet consumes that graph,
without another MSBuild evaluation, using a private config generated from the approved sources.
The harness checks the emitted assets, dependency specification and restore cache before using them.

From 0007a the guard and test jobs use the same code commit. `guards-selftest` uploads `selftest.json`
with `selftest.ci-run.json` when `scope` enables self-tests. The full test jobs
(`tier1-test-tests`, `tier1-aot-tests`, and `egress-deny-tests`) run in parallel with the guard
self-tests using the committed fallback. Separate live-coverage jobs (`tier1-test`, `tier1-aot`
and the required `egress-deny` aggregate) need `guards-selftest`, download the `self-test`
artifact and re-run the three coverage test classes with `GHCP_SELFTEST_REQUIRED=1`; a missing
artifact fails the job, so a PR deleting a listed self-test case cannot pass on the frozen
fallback. Gating every consumer on the producer job removes the artifact download race without
blocking the full test jobs on the guard self-tests. `egress-deny` also needs
`egress-deny-tests` and fails unless every needed job result is `success`; the self-test job is
required by the `guards` aggregate whenever scope enables it. Each tier-1 full test job uploads
its own `test-trx-*` artifact with digest-bearing `ci-run.json` sidecars, `egress-deny-tests`
uploads one for its full test group, `tier1-smoke` uploads `smoke.json` and `smoke-captures`,
and `tier1-test-tests` uploads the TRX and filtered counts derived from that same run.
`tier1-captures` downloads the test and smoke capture artifacts and runs
`deprecated-field-guard-captures` over both sources; it skips the repository-wide restore preflight
and NuGet cache because that check only reads JSON artifacts. `tier1-test` and `tier1-aot` also
skip that duplicate preflight because their `DotNet.test`/`DotNet.restore` calls perform the
single-cell locked restore check themselves, while `guards` and `tier1-build` always run the
repository-wide restore preflight. To collect clause evidence, unpack `self-test`
and the `test-trx-*` artifacts into separate subdirectories of one directory, then pass it to
`evidence-clauses --trx`. Use a single CI run and attempt. The receipt names passing test mappings;
commands in the clause map are recorded separately and require their own judging artifacts. Merge
all `filtered-counts-*` artifacts under a separate common root, preserving `<project>/<rid>/` (and
the goal subdirectories for non-0007a plans) for `trx-counts`. `evidence-clauses --verify` remains
available for a committed 0007a receipt, but new goals do not commit generated mutation/evidence
logs and their PRs pass `evidence-guard` without them.

CI time budget (`ci.yml`, 2026-12-28): the previous single-job shape paid one serialize-everything
critical path (~104 min wall, win-x64 77.8 min, guards 26 min, egress-deny 12 min). The workflow
now runs `scope`, the five guard roles, the ten tier-1 phase jobs per RID, `egress-deny-tests`,
`egress-deny` and `tier2` in parallel. Every job shares the same `actions/cache` NuGet key;
`tier1-build` uploads the Release/obj tree consumed by the `tier1-test*`/`tier1-aot*` jobs, and
`tier1-publish` uploads both
`artifacts/publish/<rid>` and `artifacts/publish-tools/<rid>` for `tier1-smoke` and the release
artifacts. `trx-counts --capture` runs once per RID in `tier1-test-tests` and derives all 63 filtered
counts from the single Gate test TRX, removing the 20 per-goal filtered test processes. Guard
self-tests run full on Ubuntu; Windows runs the OS-specific set in `guards-selftest-win`
(`dependency-guard.CL-7.*`, `corpus-capture.stdout-to-file`, `scrape.process-published-ghcp` and
the two CLI process checks), while `guards-cli` also keeps the CLI process checks on Ubuntu. On
pull requests `scope` enables them only when `.harness/**`, `.github/workflows/**`, `build.fsx`,
`contract/**`, `Ghcp.slnx`, `*.csproj`, `packages.lock.json`, `bench/results/**` or the guarded
`Directory.*`, `global.json`, `nuget.config`, `.editorconfig` or `BannedSymbols.txt` files change,
and always on push/workflow_dispatch. Required check names are preserved with aggregate jobs:
`guards` (all five guard roles, fail-closed with `if: always()` and a result check),
`windows-latest / win-x64`, `ubuntu-latest / linux-x64` (both `tier1` aggregates with the same
fail-closed shape and a dependency on `guards`) and `egress-deny` (tests in `egress-deny-tests`,
live coverage in the required aggregate); no ruleset edit is needed.

For a local tests-only gate, first run `dotnet fsi build.fsx self-test --json artifacts/selftest.json`.
For a direct evidence test run, also generate `artifacts/smoke.json` with
`dotnet fsi build.fsx smoke --json artifacts/smoke.json`, or set `GHCP_SELFTEST_RESULTS` and
`GHCP_SMOKE_RESULTS` to the absolute paths of existing reports. The evidence tests compare
report names against independent expectation files, not lists generated from the commands.

Embedded-UI build order: `ui` runs once per workflow, and every publish job consumes the same
artifact, so all RIDs embed byte-identical assets. Before 0017a no UI exists and `smoke` does not
pass `--require-ui`.

From 0019a, `ci.yml` sets `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` alongside the existing telemetry
opts. `guards-selftest-win` (windows-latest) runs `dotnet fsi build.fsx msalruntime-fetch` before
`self-test --filter-prefix dependency-guard.CL-7.`; the win-x64 tier-1 test and AOT jobs also run
the fetch before their test gate; `msalruntime-fetch [--feed <url>]`
is the only step that reaches nuget.org (the host's default flat-container feed may need `--feed`).
The offline `guards` core and `guards-selftest` (Ubuntu) never run the fetch: the Ubuntu self-test
reports the CL-7 NativeAOT fixture as `not run (no cache)` (never PASS), and a missing cache on
Windows with `CI=true` fails with "run `msalruntime-fetch`". The CL-7 prefix and unsigned-image
cases only need the cached image
bytes, so they run on any host that has the cache (any OS or RID); only the NativeAOT fixture case
needs a win-x64 host too. Linux and macOS jobs build, AOT-publish, run `dependency-guard
--binaries` (the content check needs no cache) and smoke `m365 install` with the unsupported cause.

## Parser rule (0002d)

<a id="parser-rule"></a>
<a id="parser-rule-parity"></a>
<a id="waiver-schedule"></a>

Guards, checkers, validators and verification steps are built on real parsers or analyzers: the SDK's
Roslyn for C#, the SDK's FSharp.Compiler.Service for F#, ast-grep for non-C# structural patterns,
XDocument/JsonDocument/STJ/Markdig for structured files and Markdown, and structured tool output.
Mutation evidence is read from TRX/JSON/SARIF/binlog/`git -z`, never from console text. String work is
allowed only inside the closed primitive list at `.harness/parser-primitives.json` (exact equality,
path algebra, split on one fixed delimiter, typed producers) or for a temporary, ratcheted waiver in
`.harness/scrape-waivers.json`. Every primitive has one row here and one doc row; the list grows only
through `.harness/parser-primitives-planned.json` plus a must-fail self-test case.

Goal 0007a makes a one-time, base-pinned registry migration to keep source-literal matching on
Roslyn token values: it adds the `SourceRules` call sites to the existing ordinal primitives and
admits only the two dedicated typed operations below. Later registry changes still require a
reviewed plan. `scrape.use.compare-info` rejects direct `CompareInfo` searches.

Goal 0007b plans its evidence-harness text primitives the same way, in steps: this repository carries
the planned entries for `ParsedText.trimmed` (`ParsedText -> ParsedText`), `ParsedText.scannedTokens`
(`ParsedText -> ParsedText list`, one fixed Unicode-whitespace-and-delimiter-set tokenizer with the
trailing `.`, `:`, `!` and `?` trimmed and empty pieces dropped, shared by the corpus guard, the prose
check and the redactor), `ParsedText.containsNeedle` (`ParsedText * string -> bool`, one run-time
substring test such as the machine name) and `ParsedText.replacedNeedles`
(`ParsedText * (string * string) list -> string`, the redactor's whole substitution table in one
ordinal fold, so no substituted leaf re-enters a primitive); segment splitting reuses the existing
`ParsedText.tokens`, whose signature is identical, and the raw-slice splitter `ParsedText.parts` is
retired in favour of it. The goal branch consumes those planned entries, adding the applied entries,
their doc rows and their must-fail self-test cases. This precursor already applies the four bindings
the corpus harness needs but no plan can name in advance: `ParsedText.ofJsonLeaf`
(`string -> ParsedText`, callable only from `CorpusJson.parseElement` and there only with a
`JsonProperty` name or the string value of the `JsonElement` parameter it was given, optionally through
`Option.ofObj` and `Option.defaultValue ""`; a property's name must come from the loop variable of an
`EnumerateObject()` over that parameter),
`ParsedText.toParserInput` (`ParsedText -> string`, the one unwrap), `ParsedText.display`
(`ParsedText -> string`, guard messages only) and `ParsedText.length` (`ParsedText -> int`, corpus
harness files only). Their addition is pinned to those exact signatures, callers, kinds and must-fail
cases. `scrape-guard` admits a planned entry, or one of those four bindings, that is absent from the
base commit only while the goal-0007b base-registry digest matches, so the exemption cannot survive a
registry change; every other goal still needs its planned entry reviewed on the base commit first.
The same digest-gated exemption authorizes added callers of an explicit binding list
(`ParsedText.tokens/trimmed/scannedTokens/containsNeedle/replacedNeedles/ofJsonString/ofCapturedLine/
contains/startsWith/containsIgnoreCase/equals/toParserInput/display`, `PathText.relative`,
`PathText.segments`) from the fourteen corpus harness files `.harness/Corpus*.fs` and
`.harness/SelfTestCorpus.fs`. It never covers `ParsedText.Unsafe.wrap`, `SecretValue.*` or a package
producer, and `ParsedText.ofJsonLeaf` stays outside it, so the corpus files reach parsed text only
through real producers: `ofCapturedLine` included, since its `ProcCapture` comes only from an
approved `Proc` factory and its callers are narrowed further to the four capture files
(`CorpusCapture`, `CorpusCapturePrompts`, `CorpusCaptureModel`, `CorpusArtifacts`).
`ParsedText.toParserInput` additionally has to sit in its reviewed position: the text argument of
`Uri.TryCreate`, `MailAddress.TryCreate`, `Convert.FromBase64String`, `Convert.FromHexString`,
`Convert.TryFromHexString`, `Convert.TryFromBase64String`, `Base64Url.DecodeFromChars`,
`Base64Url.TryDecodeFromChars`, `Base64Url.IsValid`, `Version.TryParse`, `Double.TryParse` or
`JsonDocument.Parse`, each pinned to the framework assembly that declares it, directly or through a
char-span conversion or a string concatenation inside that argument, or through a local bound to that
argument and used nowhere else; or the argument of the one reviewed redaction consumer,
`CorpusRedaction.substitutionKey` (`string -> SubstitutionKey`, pinned by its declaring module, member
and file), which types the scratch commit ids the capture driver substitutes. That consumer takes the
realized text from one reviewed caller only, `CorpusCapturePrompts.scratchShas` (pinned by file, module
and binding); a call from any other binding leaves its argument unreviewed and fails, and so does
reading the key back. A string the unwrap reassembles
for `JsonDocument.Parse` may only be re-read into a leaf by `ParsedText.ofJsonString
document.RootElement`, and the document may reach nothing else: the `use` binding's disposal counts
only as the compiler's null check on the variable plus the framework `Dispose` on it, so a read of the
document in that condition, or a harness function that happens to be called `Dispose`, fails.
`ParsedText.display` is accepted only inside the message argument of the corpus guard's finding
constructor (`CorpusGuardModel.finding`): the message a guard reports is the only thing a displayed
leaf may become, and a comparison, dictionary key, receiver, condition, format string or other
argument fails `SCRAPE.primitive-consumer`. Inside that message the leaf may pass through `sprintf`
(`PrintFormatToString`, never `%a` or `%t`, which hand the realized string to a printer function or a
thunk), `String.Format` without an `IFormatProvider` (format at argument 0) and
`StringBuilder.Append`/`AppendLine`, each pinned to its assembly. A formatter is identified by its
assembly and member alone: a corpus function that merely takes a `PrintfFormat` argument is not a
message format, and the format expression of a print application is walked like any other child, so a
banned call inside it is reported. The sink must also be terminal: its
result may only be an element added to the findings list (a list literal, `::`, or an `Add` of a
findings collection), its return type is the guard's finding record (`CorpusGuardModel.Finding`), and
its own body must build that record with the message stored in the record's `Message` field, which no
corpus file reads. `ParsedText.length` stays inside the corpus file set. Three round-trips stay out of
scope and are stated limits: a gated parser that returns its input text (`Uri.OriginalString`), a
document parsed from the unwrap itself (`JsonDocument.Parse (toParserInput leaf)`), and a gated
decoder's output re-encoded to text (`Convert.ToBase64String (Convert.FromBase64String
(toParserInput leaf))` and its hex equivalent). Each re-derives the same bytes and cannot invent text,
so a guard would have to misuse it deliberately to launder. This repository also admits `gh` and
`claude` as constant executables: the capture driver lists the run's artifacts through `gh` and
launches the pinned CLI headless inside its sandbox.

Goal 0002e makes a one-time, base-pinned registry migration (pinned to its pre-0002e
`.harness/parser-primitives.json` SHA-256) to register `EvidenceLifecycle.mergedGoalStemsAt`
(renamed from `mergedGoalIdsAt`) on `LineText.lines`, `GitZ.records`, `EvidenceLifecycle.stemId`
and `SquashTitle.parse` (reading `git log --first-parent --format=%s` through `LineText.lines`
instead of the planned `-z` subject path) and to register `SourceLiteralGuard.baselineAdditions`
on `GitZ.records` (reading NUL-delimited `git log --format=%H -z` output instead of a
`TextFieldParser` reader). Later registry changes still require a reviewed plan.

| Primitive | Kind | Why it is trivially complete |
|---|---|---|
| `PathText.isUnder` <a id="primitive-PathText.isUnder"></a> | path | `Path.GetRelativePath` + first-segment `..` test; no string interpretation. |
| `PathText.segments` <a id="primitive-PathText.segments"></a> | path | fixed `/` split of a repository path. |
| `PathText.relative` <a id="primitive-PathText.relative"></a> | path | `Path.GetRelativePath` with separators normalized to `/`. |
| `LineText.lines` <a id="primitive-LineText.lines"></a> | exact | fixed CRLF/LF split of captured output with trailing empty dropped. |
| `LineText.single` <a id="primitive-LineText.single"></a> | exact | requires exactly one captured line. |
| `HarnessList.read` <a id="primitive-HarnessList.read"></a> | exact | one exact list entry per non-empty CRLF/LF line. |
| `GitZ.records` <a id="primitive-GitZ.records"></a> | exact | NUL-delimited `git ls-files -z` records. |
| `EvidenceLifecycle.stemId` <a id="primitive-EvidenceLifecycle.stemId"></a> | exact | piece 0 of a goal stem split on the single `-` delimiter; the goal id grammar. |
| `MsBuildList.items` <a id="primitive-MsBuildList.items"></a> | exact | MSBuild item-list separators `;`, `,`, space, tab, CR, LF. |
| `GoalStatus.firstWord` <a id="primitive-GoalStatus.firstWord"></a> | exact | split the parsed Markdown status line on spaces or tabs, require the exact `Status:` label, and return its first value word without stripping punctuation. |
| `SquashTitle.parse` <a id="primitive-SquashTitle.parse"></a> | exact | space-separated conventional commit title pieces against closed sets. |
| `Identifier.words` <a id="primitive-Identifier.words"></a> | exact | `SnakeCaseLower` then fixed `_` split. |
| `Identifier.hasSuffix` <a id="primitive-Identifier.hasSuffix"></a> | exact | last word equals the suffix. |
| `Display.truncate` <a id="primitive-Display.truncate"></a> | exact | `List.truncate` whole lines. |
| `Cli.splitList` <a id="primitive-Cli.splitList"></a> | exact | fixed comma split, trimmed, empty dropped. |
| `Repo.lineCount` <a id="primitive-Repo.lineCount"></a> | exact | count `\n` pieces minus a trailing empty piece. |
| `ParsedText.equals` <a id="primitive-ParsedText.equals"></a> | exact | ordinal equality on typed parser leaves and rule values. |
| `ParsedText.startsWith` <a id="primitive-ParsedText.startsWith"></a> | exact | ordinal prefix on typed parser leaves and rule values. |
| `ParsedText.contains` <a id="primitive-ParsedText.contains"></a> | exact | ordinal substring on typed parser leaves and rule values. |
| `ParsedText.containsIgnoreCase` <a id="primitive-ParsedText.containsIgnoreCase"></a> | exact | ordinal-ignore-case substring on typed parser leaves and rule values; only the source-literal witness uses it. |
| `ParsedText.tokens` <a id="primitive-ParsedText.tokens"></a> | exact | fixed delimiter split on a typed parser leaf; the MSBuild item-list form splits on semicolons and trims entries before checking item identities. |
| `ParsedText.scannedTokens` <a id="primitive-ParsedText.scannedTokens"></a> | producer | fixed whitespace and delimiter-class tokenizer with trailing `.` `:` `!` `?` trimmed and empty pieces dropped; the corpus guard, prose check and redactor. |
| `ParsedText.containsNeedle` <a id="primitive-ParsedText.containsNeedle"></a> | exact | ordinal substring test with a needle the closed rule table cannot name (the machine name, a scanned credential prefix); corpus guard and redactor only. |
| `ParsedText.replacedNeedles` <a id="primitive-ParsedText.replacedNeedles"></a> | exact | ordinal in-leaf replacement for the redactor's run-time values, returning the realized text. |
| `ParsedText.trimmed` <a id="primitive-ParsedText.trimmed"></a> | producer | typed parser leaf without its surrounding whitespace; the corpus driver and guard. |
| `ParsedText.ofJsonString` <a id="primitive-ParsedText.ofJsonString"></a> | producer | STJ string-value or property-name leaf producer. |
| `ParsedText.ofXmlValue` <a id="primitive-ParsedText.ofXmlValue"></a> | producer | XDocument leaf producer. |
| `ParsedText.ofUriComponent` <a id="primitive-ParsedText.ofUriComponent"></a> | producer | Uri component producer. |
| `ParsedText.ofSseData` <a id="primitive-ParsedText.ofSseData"></a> | producer | SSE data leaf producer. |
| `ParsedText.ofHeaderValue` <a id="primitive-ParsedText.ofHeaderValue"></a> | producer | HTTP response header producer. |
| `ParsedText.ofCapturedLine` <a id="primitive-ParsedText.ofCapturedLine"></a> | producer | captured process line producer. |
| `ParsedText.ofSyntaxValueText` <a id="primitive-ParsedText.ofSyntaxValueText"></a> | producer | Roslyn token value-text or symbol-name leaf producer. |
| `ParsedText.ofMarkdigLiteral` <a id="primitive-ParsedText.ofMarkdigLiteral"></a> | producer | Markdig literal content producer. |
| `ParsedText.toParserInput` <a id="primitive-ParsedText.toParserInput"></a> | exact | the one unwrap, accepted only as the text argument of a gated parser (`Uri`/`MailAddress` creation, the Base64 and Base64Url decoders, `Version`/`Double.TryParse`, `JsonDocument.Parse`), each pinned to its framework assembly, directly or through a char-span conversion or a string concatenation inside that argument; or as the argument of `CorpusRedaction.substitutionKey`, the reviewed redaction consumer of the scratch commit ids, pinned by its declaring module, member and file. A reassembled string is re-read only by `ParsedText.ofJsonString`, and the document's only other use is the `use` binding's null check and framework `Dispose`. Stated limits: `Uri.OriginalString`, a document parsed from the unwrap itself, and a gated decoder's output re-encoded to text. |
| `ParsedText.display` <a id="primitive-ParsedText.display"></a> | exact | realized text for a guard message only: inside the message argument of `CorpusGuardModel.finding`, through `sprintf` (no `%a`/`%t`), `String.Format` without an `IFormatProvider` (format at argument 0) or `StringBuilder.Append`/`AppendLine`, each pinned to its assembly; a comparison, key, receiver, condition, format string or other argument fails. The sink is terminal: its result may only be an element added to the findings list, its return type is `CorpusGuardModel.Finding`, and its body must store the message in that record's `Message` field, which no corpus file reads. |
| `ParsedText.length` <a id="primitive-ParsedText.length"></a> | exact | character count of a parsed leaf, taken before a decoder runs; corpus harness files only. |
| `ParsedText.isCredentialBlob` <a id="primitive-ParsedText.isCredentialBlob"></a> | exact | lexical credential class: a 32-character-or-longer token over the base64 alphabet, which contains every hex digit, judged as characters so an odd-length hex token or an unpadded base64 token still counts; corpus harness files only. |
| `ParsedText.ofJsonLeaf` <a id="primitive-ParsedText.ofJsonLeaf"></a> | producer | leaf the corpus parser read from the document; callable only from `CorpusJson.parseElement`, and there only with the `GetString` value or a `Name` of the `JsonElement` parameter it was given, optionally through `Option.ofObj` and `Option.defaultValue ""`, with a property name coming from the loop variable of an `EnumerateObject()` over that parameter. |
| `ParsedText.Unsafe.wrap` <a id="primitive-ParsedText.Unsafe.wrap"></a> | producer | private constructor bridge used only by package factories. |
| `RuleText.ofRuleTable` <a id="primitive-RuleText.ofRuleTable"></a> | producer | typed rule-table constructor. |
| `RuleText.ofSourceLiteral` <a id="primitive-RuleText.ofSourceLiteral"></a> | producer | JSON string leaf from the source-literal rule table, accepted only in the source-rule reader. |
| `SecretValue.ofPlantedFixture` <a id="primitive-SecretValue.ofPlantedFixture"></a> | producer | planted smoke secret constructor. |

Before restore, verify the repository NuGet configuration and evaluated restore sources. A feed
violation stops the gate before restore or analyzer loading. `restore [--configfile <path>]` uses the
same preflight and restores the solution in locked mode. The egress guard reads evaluated project
items without restoring, and runs on each tier-1 host to cover host-specific MSBuild conditions.
The analyzer host runs a locked restore of the solution and both harness projects once per invocation.
Security guards share evaluation-only properties and items per project, configuration and RID. The
analyzer host separately caches target-derived compile inputs (`ReferencePathWithRefAssemblies`,
generated `Compile`, `Analyzer`, `AdditionalFiles` and `EditorConfigFiles`); target execution never
replaces the evaluation-only security checks. Independent queries run with bounded concurrency.
The child compiles through Roslyn `CSharpCompilation` with in-memory `CompilationReference`s in dependency order,
runs `CSharpGeneratorDriver`, and runs diagnostic suppressors through `CompilationWithAnalyzers`.
MSBuild's `BeforeCompile` hooks provide generated inputs such as the test platform entry point without
running `CoreCompile`. The host identifies intermediate generated inputs using MSBuild's normalized
`IntermediateAssembly.FullPath`, not the raw `IntermediateOutputPath` property.
The C# and F# servers run inside the selected SDK, use its compiler assemblies and verify their
identity. Their logging reference comes from the runtime selected by FSI, including servicing
patches. The F# server handles `scrape-guard`, its baseline and input checks, and F# load-order
queries. The C# server never runs those checks; the F# server never compiles a Roslyn cell. Both use
the same reviewed FSI loader, so process isolation refers to the analysis workloads, not which
assemblies FSI references while compiling the loader. Roslyn compilations and FCS typed trees never
share a resident process. The F# scan releases each project's typed cache after extracting findings
and uses.

The gate sends the C# guards together, each with its original scope and evaluated build matrix.
The server opens one configuration/RID cell, reuses exact-input compilations among guards in
that cell, and releases the compiler graph before opening the next cell. The cross-cell state is
findings, coverage, and rule facts such as trust allowlist coverage, resolved banned symbols and
suppression locations. Standalone guards use the same cell loop. Fixture overlays only recompile
the affected project subgraph and are not cached. Metadata references are keyed by path and
replaced when the file identity changes. On the merged step-2 matrix the batched C# server peaks
at 2,458 MiB working set / 2,388 MiB private bytes and the F# scrape server at 3,087 MiB / 2,638 MiB.

Self-test fixture trees are batched the same way: one `FixtureFamilies` request carries every tree
of a guard family (`fixture-batch:<guard>`, one plan per tree), so the family's project
compilations and metadata references are built once instead of once per case. Fixture overlays still
recompile only the affected project subgraph and are never cached; the trees share the cell cache
for every project they do not overlay, and each tree's findings come back by plan index (the batch
response is an array of findings-or-failure in plan order, because a family names its guard in every
plan). A fixture tree outside `<repo>/.harness/fixtures/<guard>/` keeps the single-tree request the
fixture cases used before batching. The family's per-tree compilation garbage is collected when the
child's working set passes half the analyzer budget, so a 45-tree family peaks at 1,046 MiB working
set / 965 MiB private bytes locally instead of paying one compaction per tree. On CI the `guards /
self-test` run peaks at 2,761 MiB working set / 2,056 MiB private bytes (C# server 1,657 / 2,056)
against the 4 GiB budget. A family request waits `min (5 * trees) 15` minutes, so a hung tree fails
that family's cases with `SCAN.host` inside the 30-minute job instead of letting the job be
cancelled. The scrape guard request, which compiles both harness projects through FCS, waits 10
minutes instead of 5 because the harness grows with every goal; the 30-minute job still bounds it. A
request-level failure applies to every tree of the family, which is coarser than the
per-tree diagnostics of the single-tree request; verdicts are never masked because each tree's
expected rule still has to appear. A restore-policy breach reaches a family tree as that tree's
`SCAN.restore` from `prepareScan`'s restore step rather than the individual policy findings the
single-tree path returns first; nothing is scanned and no case turns green either way.

Scan responses carry the child's own high-water working set and private bytes.
`gate --group guards --json` reports both counters by server role under `analyzerMemory.processes`,
with per-request `wallMs`; the C# guards batch appears as `csharp-guards`, and self-test fixture
families as `fixture-batch:<guard>`. The `analyzer-memory` check
compares the highest reading of each counter across child processes with the budget in
`AnalyzerHostMemory.fs`. It is a per-process limit, not a sum or a machine-wide memory reading.
Waivers are per repo-relative file and API, optionally narrowed to one binding, in
`.harness/scrape-waivers.json`; `scrape-guard` parses the FCS typed trees for Debug and Release, rejects
scraping APIs, process shells/grep, unchecked F# files and bad hash directives, and
checks primitive bodies, callers, signatures, docs, list format and waiver reasons.
`source-literal-guard` loads its protocol rules in the C# child and reuses the host's
compile inputs, generator runs and `SCAN.*` failures. `harness-compile` builds both harness
projects and checks the analyzer loader against the analyzer project's compile items.

`scan-parity` reconciliations use schema 1 with a `reconciliations` array. Each entry identifies an old
finding by `rule`, `path`, and `line`; give it either a `newLine` and, for a cross-file move, a
`newPath`, or `reason: "inside a comment"` with the old source tree supplied by `--old-root`.
A move consumes one unmatched head finding at its destination; `newRule` is only for the approved D11 migration.
Redundant moves and comments covering exact matches fail. Roslyn must confirm any remaining comment exception
contains only comment trivia. Unmatched old findings or invalid reconciliations fail the command.

**Temporary waiver schedule and ratchet.** `.harness/scrape-waivers.json` holds per-scope per-API use
counts with `until` goals; `scrape-guard` compares counts to the base (`SCRAPE.waiver-grew`,
`-new`, `-until`, `-expired`, `-stale`, `-slack`). Goal 0002e removed the `EvidenceGuard`,
`EvidenceLifecycle`, `DotNet`, `TestEgress`, `AotTests` and `SelfTestEvidence` waivers (and the
retired `EvidenceLog` module). The remaining schedule until `0002f`: `NamingGuard`,
`SliceDepsGuard`, `CSharpDeclarations`, `WorkflowGuard`, `HarnessCompile`, `Publish`, `Smoke`,
`SmokeSupport`, `SmokeChat`, `LocGuard`, `Repo`, `Output`, `SelfTest`, `FileTypeGuard`, `Cli`,
`BenchReport`, `BenchMacro`, `BenchMicro`, `MsBuild`, `Proc`, `LockfileGuard.uiNpmrcFindings`, the
two `list-format` entries (`loc-ratchet.txt`, `slice-dependencies.txt`) and
the one RS0030 entry (`Ghcp.CodecTests.Platform.WinRtAbiTests.ReadInterop`) until `0002f`. Zero
waivers remain after 0002f. Rule ids: `SCAN.host`, `SCAN.restore`, `SCAN.sdk-mismatch`,
`SCAN.compilation-error`, `SCAN.inactive-code`, `SCAN.roslyn-behind`, `SCAN.fixture-owner`; `SCRAPE.use`,
`process`, `unchecked-file`, `hash-directive`, `primitive-signature`, `primitive-caller`,
`primitive-consumer`, `primitive-body`, `primitive-new`, `primitive-planned`, `primitive-widened`,
`primitive-removed-doc`, `primitive-doc`, `list-format`, `regex-comment`, `rule-doc`, `waiver-reason`, `waiver-grew`,
`waiver-new`, `waiver-until`, `waiver-expired`, `waiver-stale`, `waiver-slack`; `BANNED.suppression`,
`BANNED.justification`, `BANNED.symbols`. Stated limits: a conditional element under a property
indirection false in every queried configuration is not seen; a gated parser that returns its input
text or a document parsed from the unwrap itself is not followed; fixture files must compile under the
owning project settings; `.npmrc` stays on its temporary waiver until 0002f.

### Worker guidance (paste verbatim)

```text
- Parsers only: Roslyn for C#, FCS for F#, XDocument/JsonDocument/STJ for structured files, Markdig for Markdown, ast-grep for other languages.
- Never add Regex, Split, Contains, IndexOf, StartsWith/EndsWith, Substring or char loops over source text, logs or tool output.
- String work is legal only in a named primitive from .harness/parser-primitives.json (or a ratcheted waiver with a reason and decision anchor).
- New primitive: add doc row + must-fail self-test case + planned entry; never widen callers/delimiters without review.
- Process calls only through Proc.* with a compile-time constant executable from dotnet/git/gitleaks/ast-grep/product binaries/gh/claude; no shells, grep, rg, sed, awk, jq.
- F# files must be Compile items of the harness projects (or build.fsx/.harness/All.fsx); no unlisted files or ad-hoc #r paths.
- Scanner/rule output is structured JSON/SARIF/TRX/binlog/git -z; never scrape console layout.
- Zero-match filters fail; never accept MTP exit code 8 as success.
```

### `.harness/analyzers/` modules

| Module | Purpose |
|---|---|
| `HostMain.fs` | Child entry point, response JSON and guard dispatch. |
| `ProjectCompilation.fs` | MSBuild JSON to Roslyn compilations + generators + suppressors. |
| `FixtureCompilation.fs` | Fixture tree overlay compilation and owner check. |
| `FindingJson.fs` | Shared finding JSON types and line helpers. |
| `TrustRules.fs` | Trust semantic rules. |
| `PlatformRules.fs` | Platform boundary semantic rules. |
| `SecretLogRules.fs` | LoggerMessage parameter and structured template key rules. |
| `DependencyRules.fs` | Dependency source XML/JSON/C# rules. |
| `BannedRules.fs` | Banned API configuration, suppressions, symbols and analyzer diagnostics. |
| `ScrapeModel.fs` | FCS/typed-tree helpers, primitive and waiver records, hash directives. |
| `ScrapeChecks.fs` | Markdig doc checks, list-format validation, primitive/waiver ratchet checks. |
| `ScrapeRules.fs` | FCS typed-tree meta-guard and waiver ratchet. |
