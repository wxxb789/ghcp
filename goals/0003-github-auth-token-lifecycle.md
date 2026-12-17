# 0003 - Platform seams, device-flow auth, credential store, token lifecycle, ghc-proxy import

Status: Ready
Prerequisite: 0002 accepted
Design: [docs/design.md](../docs/design.md) (decisions 3, 8, 14; D9, D10), [slice-map](../docs/design/slice-map.md) (`Platform/`, R9),
[security](../docs/design/security.md) (token storage, origins), [canonical-ir section 2](../docs/design/canonical-ir.md) (credential M + N)
Parity rows: device flow (`auth`), token origins + store, exchange + scheduled refresh, on-demand/401 refresh, account type,
`auth --account/--show-token`, `start --show-token/--account-type/-a`, `import-ghc-proxy`.
Reference (ghc-proxy v0.12.6): `src/auth.ts`, `src/lib/{credentials,paths,token,atomic-file}.ts`, `src/clients/{github-client,copilot-token,api-config}.ts`, `copilot-client.ts:115-185`.

## Why

A user runs `ghcp auth` once (or imports ghc-proxy's files) and `ghcp start` keeps a valid Copilot token
indefinitely, stored owner-only on every tier-1 OS. This first OS-specific goal fixes the platform seam shape.

## Scope

- **Platform seams** (`src/Ghcp/Platform/`, one interface per concern, selected once in `PlatformRegistration`;
  shared Linux/macOS code in `Platform/Unix/`). Implementations take an env/home accessor, so no test mutates
  process env.
  - `IAppDataLocation`: app dir per security.md; `GHCP_HOME` (must be absolute, else exit 2); Linux ignores an
    empty or relative `XDG_DATA_HOME`; also the ghc-proxy dir `<home>/.local/share/ghc-proxy` (all OSes).
  - `ICredentialProtector`: Unix is identity over the canonical Base64 (a `dpapi:v1:` value is an error naming
    the account). Windows: `"dpapi:v1:" + Base64(DPAPI CurrentUser, no entropy, over the ASCII canonical
    Base64)` via `System.Security.Cryptography.ProtectedData`; its reader also accepts a plain canonical value,
    and the next write protects every account.
  - `IOwnerOnlyFileStore`: atomic write through a writer callback (same-dir temp file, flush to disk, rename;
    Windows retries a sharing violation at 10/25/50 ms via `TimeProvider`). Unix: dir `0700`, file `0600` at
    creation. Windows: the app dir gets a protected DACL (current user + SYSTEM, no inheritance). On load, a
    wider mode or DACL (or missing owner bits on Unix) is repaired with one warning naming the path and the
    actual problem.
  - `IExternalProcessLauncher`, only `OpenUrl(Uri)` here (shell-execute / `open` / `xdg-open`); `https` or loopback `http` only.
- **Slices.** `GitHubTokenStore`: `credentials.json` v1 (`version`, `activeAccount`, `accounts{name:
  {githubToken, gheDomain?}}`), unknown root/account fields preserved, ghc-proxy `decodeToken` rules and error
  texts, output 2-space JSON + `"\n"` (UTF-8, no BOM), in-process writes serialized. `GitHubDeviceFlow`: client id
  `Iv1.b507a08c87ecfe98`, scope `read:user`, endpoints on `githubBaseUrl` (`GHCP_GITHUB_BASE_URL`), then
  `GET {api}/user` before persisting. `AuthCommand`, `GhcProxyImport`, `CopilotTokenExchange` (exchange,
  scheduled + on-demand refresh). `Kernel/UpstreamCredentials/` holds `IUpstreamBearerSource` +
  `UpstreamBearer(ApiBase, Token, ExpiresAt)`, the seam M365 (0019) also implements. It replaces
  `CopilotUpstreamState`, and `UpstreamDispatcher` consumes it. `GhcpCli` moves to `Hosting/`. The new
  `.harness/slice-dependencies.txt` rows and slice-map table edits land in this PR.
- **Behavior pins** (ghc-proxy unless marked delta):
  - Origins: `--github-token` > `GHCP_GITHUB_TOKEN` > store (`activeAccount`); `GH_TOKEN` never read; flag/env
    never write the store. Store origin with no credential, or `/user` answering 401/403, runs the device flow
    and persists when the terminal is interactive, and otherwise exits 2 with a message pointing at
    `--github-token`, `GHCP_GITHUB_TOKEN`, or `ghcp auth`; interactive means stdin and stderr are not both
    redirected. An active account with `gheDomain` is refused (exit 1, "GHE accounts need Goal 0013").
  - Device flow: poll every `interval + 1` s; `authorization_pending` continues; `slow_down` adds 5 s,
    cumulative. `expired_token`, `access_denied`, any other `error`, a malformed 200 body, or passing the
    code's `expires_in` stops with the error named and nothing written (delta D10). A poll 5xx or transport
    error retries at the current interval until the deadline. A failed device-code request exits 1 before a
    code is printed. `--open-browser` (ghcp-only, off by default) calls `OpenUrl`; its failure prints one line
    and polling continues.
  - Exchange: missing `endpoints.api` falls back to the account-type base (`individual` ->
    `api.githubcopilot.com`, else `api.<type>.githubcopilot.com`); an invalid `-a` warns and uses `individual`.
  - Scheduled refresh at `max(30 s, refresh_in - 60 s)`, rescheduled from each new `refresh_in`. A failure keeps
    the old token and retries in 45 s. Statuses {408, 429, 500, 502, 503, 504, 529} and transport errors retry
    at 5/10/20/40 s; others do not.
  - Before dispatch, `now >= expires_at` refreshes first. A Copilot 401 triggers one on-demand refresh shared by
    concurrent callers (single flight; an attempt finished < 5 s ago is reused), then exactly one replay of the
    same bytes, whose response is final. A failed refresh returns the original 401.
  - `--show-token` prints the GitHub token (auth, start) and each Copilot token to the console only, never
    through `ILogger`.
  - `auth --account <n>`: `^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$`, `m365` reserved. A new store's active account is
    the first one written (default `default`); later writes keep it.
  - `import-ghc-proxy [--from <dir>]` validates everything, then writes. It refuses (exit 1, nothing written,
    dest dir not created) a missing source `credentials.json`, any store read error, invalid Base64 (account
    named), a source `config.json` holding `githubToken` or a `config.json.github-token-migration.bak` ("run
    ghc-proxy once to finish its migration"), and a dest that already has either file. It decodes each value,
    re-encodes it through `ICredentialProtector`, copies `config.json` byte-identical and keeps `gheDomain` and
    unknown fields. If the second write fails, the first is removed.
- **Mock** (small; fakes `ghu_FAKE...`): `POST /login/device/code` (interval, `expires_in` configurable);
  `POST /login/oauth/access_token` checks client id, device code and grant type and plays a per-poll script of
  `pending|slow_down|expired|denied|token|500|malformed`, the last entry repeating (`--device-script`); `GET
  /user`; numbered Copilot tokens `mock-copilot-token-000N` with configurable `expires_at`/`refresh_in` and
  optional omission of `endpoints.api`; control `tokenStatus` and `revokeCopilotTokens` (all issued tokens 401).
- **Smoke** (published binaries, every RID; temp `GHCP_HOME`, every base URL on the mock): `auth` with script
  `pending,token` (file `0600` in a `0700` dir on Unix, `dpapi:v1:` value on Windows); `start` with no flag or
  env token, chat S1; `revokeCopilotTokens`, chat S1 still 200 and exactly 2 exchanges captured;
  `import-ghc-proxy` from a temp fixture copy exits 0 with the source hashes unchanged.

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0 on the implementation host; the PR CI run on the final head is green on
     all three tier-1 jobs (`test`, `test --aot` with JIT = AOT CodecTests count, extended `smoke`).
   - Platform tests live in `tests/Ghcp.CodecTests/Platform/` (so they also run NativeAOT). Each runs on every
     RID and asserts that OS's branch; none is skipped. Windows: DPAPI round-trip, protected DACL, plain-value
     acceptance. Unix: `0600`/`0700` and repair. Every OS: app-dir paths, `OpenUrl` start info.
   - Device-flow and refresh tests use `FakeTimeProvider` (`Microsoft.Extensions.TimeProvider.Testing`, new
     test-only row in aot-and-dependencies.md), intervals >= 30 s and `[Timeout(10_000)]`, so real waits fail.
   - Each proof test below exists, passes, and fails under its mutation. Inputs are minimums: every branch the
     implementation adds gets a row.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Encoding (CodecTests table) | canonical (incl. `+`/`/`: `ghu_FAKE~~??0001`); empty; missing padding; extra padding `Z2h1X0ZBS0VfMDAwMR==`; base64url; surrounding whitespace; whitespace token `IGdodV9GQUtFXzAwMDEg`; invalid UTF-8 `/w==` | round-trip or trim check removed |
   | Store reads | missing file (none); invalid JSON; `version: 2`; schema-invalid; missing active account; invalid Base64. Each gives ghc-proxy's message and leaves the file byte-identical | error swallowed or file rewritten |
   | Store writes | fresh file byte-equal to `Fixtures/GitHubTokenStore/fresh-default.json`; unknown fields survive; writer throws mid-write, so the target stays byte-identical with no temp left; 16 concurrent saves keep 16 accounts | non-atomic write; writer gate removed |
   | Platform | `0600`/`0700` and repair of `0755`/`0644` (Unix); DPAPI envelope round-trip; a tampered envelope names the account; protected DACL and repair (Windows); registration picks this OS's types; `OpenUrl` refuses `file:`, `javascript:` and non-loopback `http` | identity protector on Windows; no `UnixCreateMode`; no DACL protection; scheme check removed |
   | Device flow | pending (polls at interval+1); slow_down (+5 s, twice = +10 s); expired_token; access_denied; deadline; 500 and transport error (keeps polling); malformed JSON; wrong device code; `/user` 401 (nothing written) | slow_down ignored; terminal errors treated as pending; deadline removed |
   | Origins | precedence table; `GH_TOKEN` alone is ignored (runs device flow when interactive without sending `GH_TOKEN`, exits 2 when non-interactive); flag origin never writes; no credential runs device flow when interactive; `/user` 401 re-auths; `gheDomain` refused; bad or `m365` account name (exit 2, no write) | `GH_TOKEN` read; flag origin persisted |
   | Refresh | `refresh_in` 1500: none at 1439 s, one at 1440 s; `refresh_in` 50: at 30 s; a failure keeps the old token, retry at +45 s; 503 backoff 5/10/20/40; 401 not retried; a clock jump past `expires_at` with no timer due refreshes before dispatch (chat carries token `0002`); account-type table plus invalid `-a` | skew or floor removed; pre-dispatch check removed; 401 retried |
   | 401 | one refresh and one replay (client gets 200); the replay's 401 is returned, exchanges = 2; 10 concurrent 401s, exchanges = 2, one replay each; a failed refresh returns the original 401 | retry removed; retry loop; single flight removed |
   | Import | reading back yields the decoded token (Windows: an envelope); invalid Base64 aborts with no dest dir; legacy `githubToken` and migration backup refused; existing dest refused; `gheDomain` and unknown fields kept; source hashes unchanged | Base64 decode skipped; write before validate |
   | Secrets | a full scenario (auth, start, refresh, 401 replay, failure) with every log level captured: no fake token in logs or console without `--show-token`; with it, tokens reach the console only | a token logged through a non-banned placeholder |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head, `docs/evidence/0003-github-auth-token-lifecycle.md`.
3. **Failure control.** No test or smoke step leaves loopback. A real GitHub account, a desktop browser and an
   interactive Windows 11 session are **external**: optional manual checks, never required or in CI. If DPAPI
   or the ACL APIs emit an IL warning or fail on `windows-latest`, or an OS cannot give an owner-only guarantee,
   stop and report; never skip the test or degrade silently. Mutations of another OS's platform code are proven
   by one CI run of a temporary `mut/0003` branch (expected red on the named tests; delete it afterwards).
4. **Out of scope.** GHE (`--ghe`, `gheDomain` URLs), cross-process write locking, account journal: 0013.
   `--verbose`, `config.json` reading, `/token`: 0004; child processes, `IEditorInstallProbe`: 0004b. Dashboard device
   auth: 0016/0018. `debug` paths: 0021. M365: 0019. ghc-proxy's legacy `config.json`-token migration is not
   ported (ghcp's dir never held it; import refuses it): record it as a parity-matrix delta, and update
   `device-flow` for the deadline and `--open-browser`.
5. **Evidence plan.** The proof table with the observed red test per mutation (local, or the `mut/0003` run id);
   JIT/AOT CodecTests counts per RID; CI log lines per RID with the platform tests passing; smoke output per RID;
   design-doc edits (slice-map, slice-dependencies, aot-and-dependencies, parity-matrix, security.md for the
   Windows DACL and plain-value rule) with reasons.
6. **Mergeable alone.** Yes. `--github-token`/`GHCP_GITHUB_TOKEN` keep working, and the 0001 smoke cases stay.
