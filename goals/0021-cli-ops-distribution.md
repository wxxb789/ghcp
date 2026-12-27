# 0021 - CLI completeness and release distribution

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0013a and 0013b and 0019a and 0019c accepted (may run in parallel with UI goals)
Design: [harness-and-ci](../docs/design/harness-and-ci.md) (`release.yml`, tiers), [security](../docs/design/security.md)
Parity rows: `debug [--json]`, `selfcheck [--json]`, `start --claude-code/-c`, `--dump-failed-payloads/-D`
/ `DUMP_FAILED_PAYLOADS`, release binaries.
Reference: ghc-proxy `src/{debug,selfcheck}.ts`, `src/selfcheck/*`, `src/start.ts` (claude-code prompts), `src/cli/{shell,proxy}.ts`,
`.github/workflows/release.yml`, `docs/agent-reference.md`.

## Intended advance

ghcp offers the operational CLI ghc-proxy users rely on and is installable from a GitHub release on
every tier-1 RID.

## Provisional contract

1. **Observable pass condition.**
   - `debug --json` and `selfcheck --json` validate against checked-in JSON Schemas. selfcheck
     covers listener lifecycle, error dialects, cancellation, tokenizer load and embedded UI
     integrity.
   - `--claude-code` driven with scripted stdin selects two models and prints the correct line for
     each shell (bash, zsh, fish, pwsh, cmd; table test).
   - `--dump-failed-payloads` / `DUMP_FAILED_PAYLOADS` (parity):
     - only a `/responses` upstream 400 triggers a dump;
     - the dump is `<app dir>/dumps/<status>-<ts>.json` with mode `0600`, containing `{payload,
       status, message}` and no headers;
     - after 25 failures exactly the newest 20 files remain.
   - A `release.yml` run on a test tag (fork or dry-run) produces tier-1 binaries (+ green tier-2)
     with SHA-256 checksums, all embedding the same UI. Each archive also contains `THIRD_PARTY_NOTICES.md`, including the
     Microsoft MIT notice for the transcribed `MSALRuntime*.h` declarations. Each release asset is the single binary: no
     `msalruntime`, `msc-auth`, side-by-side DLL or `Microsoft.Identity.Client*` code is shipped or
     embedded (D16, D17). The release job runs `dependency-guard --binaries` on the release artifacts, with
     the same definitions as 0019/0019a (pinned 4 KiB prefix or unsigned-image hash; UTF-8
     `Microsoft.Identity.Client.NativeInterop.dll`; never the bare string or the UTF-16 URL/notice).
   - `debug --json` reports, through the `M365BrokerCredential` entry point (`GetInstallState`, availability, last
     serving backend; new slice-dependency row `DebugCommand -> M365BrokerCredential`), for each M365 backend:
     availability, backend A's install path, pinned version and verification state, the configured
     order, and the backend that served the last token (slice-map.md chain rule 7). It never reports a token.
   - `selfcheck` verifies an installed `msalruntime` (hash + Authenticode) without loading it.
2. **Judging artifact.** `build.fsx gate`; the release workflow run.
3. **Failure control.** Publishing the real release is an operator action.
4. **Out of scope.** Container image and package managers (P2).
5. **Evidence plan.** A command -> test table; artifact list with sizes and checksums.
6. **Mergeable alone.** Yes.
