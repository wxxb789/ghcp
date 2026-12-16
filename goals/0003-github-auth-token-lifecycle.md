# 0003 - Platform seams, device-flow auth, credential store, token lifecycle, ghc-proxy import

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0002 accepted
Design: [docs/design.md](../docs/design.md) (decisions 3, 8; D9, D10), [slice-map](../docs/design/slice-map.md) (`Platform/`),
[security](../docs/design/security.md), [canonical-ir section 2](../docs/design/canonical-ir.md) (credential M + N)
Parity rows: device flow (`auth`), token origins + store, exchange + scheduled refresh, on-demand/401 refresh,
account type, `auth --account/--ghe/--show-token/--verbose` (GHE URL derivation deferred to 0013), `start --show-token`, `import-ghc-proxy`.
Reference: ghc-proxy `src/auth.ts`, `src/accounts/device-auth.ts`, `src/lib/{credentials,paths,token,atomic-file}.ts`,
`src/clients/{copilot-token,copilot-client,github-client}.ts`.

## Intended advance

A user runs `ghcp auth` once (or imports their ghc-proxy files) and `ghcp start` keeps a valid
Copilot token indefinitely, with tokens stored owner-only on every tier-1 OS through the platform
seams.

## Provisional contract

1. **Observable pass condition.**
   - HostTests (mock, `FakeTimeProvider`) cover:
     - device flow: `authorization_pending` keeps polling; `slow_down` adds 5 s to the interval and
       `expired_token`/`access_denied` stop with a clear message (improvement delta D10; ghc-proxy
       ignores both);
     - precedence `--github-token` > `GHCP_GITHUB_TOKEN` > file, with `GH_TOKEN` provably ignored;
     - scheduled refresh at ghc-proxy's `refresh_in` timing;
     - an expired token refreshed before dispatch;
     - concurrent 401s causing exactly one refresh and one retry each;
     - account-type base URLs.
   - Credential encoding (CodecTests table):
     - tokens are written as canonical Base64;
     - the reader rejects non-canonical, whitespace-padded or non-Base64 values with ghc-proxy's
       error naming the account;
     - a `credentials.json` written by ghcp on Unix is byte-for-byte readable by ghc-proxy's
       rules (fixture validated against the ported `decodeToken` rules).
   - Platform tests per OS (run on all three tier-1 CI runners):
     - Unix file mode is `0600` and directory mode `0700`;
     - Windows stored values are `dpapi:v1:` envelopes around the canonical Base64 and round-trip.
   - `import-ghc-proxy` decodes each fixture token before re-encoding:
     - Unix output equals the source values;
     - Windows output decrypts to the source values;
     - an invalid Base64 value aborts without writing;
     - the source dir stays byte-identical.
   - The smoke step `auth -> start -> chat -> forced refresh` passes against the mock with every
     base URL overridden (`githubBaseUrl`, `githubApiBaseUrl`).
   - `platform-guard` passes.
2. **Judging artifact.** `build.fsx gate` and the PR CI run on all tier-1 RIDs.
3. **Failure control.** No test touches the real GitHub. If an OS cannot provide an owner-only
   guarantee, stop and report it (do not degrade silently).
4. **Out of scope.** `config.json` pipeline and catalog (0004); GHE (0013); M365 (0019).
5. **Evidence plan.** A rule -> test table; per-OS permission evidence from CI logs.
6. **Mergeable alone.** Yes.

## Refine before activation

- Confirm the ghc-proxy `credentials.json` schema at the reference commit (multi-account shape).
