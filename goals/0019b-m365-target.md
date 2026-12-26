# 0019b - M365 Copilot gateway as a route target (gates, traffic, API)

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0013a and 0013b and 0019 accepted
Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (targets orthogonal to wires), [security](../docs/design/security.md) (gates, allowlist),
[slice-map](../docs/design/slice-map.md) (`M365BrokerCredential`, `M365Target`, `M365TargetGate`); D15-D17
Parity rows: M365 target (endpoint allowlist, catalog at `<endpoint>/models`, Messages + Responses wires), M365 target gates,
`--upstream m365`, `--msc-auth-account`, `m365.*` config, `/dashboard/api/m365*` routes.
Reference: ghc-proxy `src/clients/{m365-credential,m365-upstream}.ts`, `src/lib/{m365-endpoints,target-gates}.ts`,
`src/routes/dashboard/m365.ts`, `docs/design/m365-upstream.md`.
Split from the former 0019 (2026-12-16): the broker chain and backend B are [0019](0019-m365-broker-chain-winrt.md), backend
A is [0019a](0019a-m365-broker-msalruntime.md). The chain is backend-agnostic, so this goal does not wait for 0019a.

## Intended advance

Windows users serve M365 Copilot models next to GitHub accounts on one listener. The M365 credential from 0019 becomes
one more `IUpstreamBearerSource` for an M365 route target. No wire adapter is added (still 3 + 3).

## Provisional contract

1. **Observable pass condition.** With fake `IM365TokenBroker` backends, tests show:
   - target registration and catalog discovery;
   - endpoint allowlist enforcement (lookalike hosts, IP literals and credential URLs rejected);
   - Messages native + Responses traffic;
   - gates: non-loopback peer 403, path allowlist 400, `/token`/`/usage`/resources refused, an
     unavailable target re-acquired once (single flight, asserted by broker call count) then 503,
     and an M365-only process refusing a non-loopback bind;
   - `M365BrokerCredential` as `IUpstreamBearerSource` (`ApiBase` = the selected endpoint). As in ghc-proxy
     (`copilot-client.ts:157-160` skips the 401 refresh for M365), an M365 upstream 401 is returned as is, with no
     re-acquire and no replay;
   - the target's `unavailable` cause is bounded to 400 characters as in ghc-proxy (`m365-credential.ts:50`). It
     starts with 0019's class 2/3 hint, followed by the per-backend entries (chain rule 6), and is truncated after the
     hint, so the hint is always kept: a test with two 600-character backend entries keeps the full hint;
   - a `config.json` selector change reaches the credential through 0019's `UpdateOptions` and re-resolves the pin;
   - `config.json` `m365.authBackends`, `m365.account`, `m365.upn` and `start --msc-auth-account` bind to 0019's
     `M365BrokerOptions`; an unknown, duplicate or empty `m365.authBackends` fails `start` on every OS with the other
     `m365` errors (D11), and on Linux/macOS a valid `["winrt","msal"]` starts and the target reports `Unavailable` with
     "M365 requires the Windows token broker" (from `UnsupportedM365TokenBroker`; no OS check outside `Platform/`);
   - the dashboard M365 API routes work; the serving backend (rule 7) and backend A's install state appear in
     `/dashboard/api/m365`, read through the `M365BrokerCredential` entry point (`GetInstallState` only);
   - the `ConfigFileStore` `m365` merge (moved from 0013b by the P2-1 owner ruling) keeps unknown sub-keys:
     replace an existing stored property in place, append a new one, remove a stored property when the update
     value is JSON `null`, preserve untouched properties such as `upn` and ghcp-only `authBackends`, validate the
     merged known fields (including the Microsoft-host endpoint allowlist), leave the file unchanged on an invalid
     merged object, and delete the key on an absent update — delta `config-m365-merge` (Bytes: none), plus the
     3 moved `ConfigFileStoreTests` rows and the moved `m365`-merge mutation (r2's `c05`): parse the stored
     `m365` object through the typed schema so unknown sub-keys (`authBackends`) are dropped on merge;
   - the M365 `persistOrFail` messages `Could not update the M365 target.`, `Could not register the M365 target.`
     and `Could not remove the M365 target.` and the `Invalid M365 target settings.` 400 message land with the M365
     target methods (`registerM365Target`, `removeM365Target`, `configureM365Target`, `persistM365Target`);
   - M365 Messages requests carry the `anthropic-version` recorded in the canonical-ir.md version
     table: a dated probe at activation tries `2026-10-21` and falls back to `2023-06-01`
     (ghc-proxy `m365-upstream.ts:17`). Adoption follows the same rule as 0006: all three
     migration-2026-10-21 request-side changes handled and probed. `X-Llm-Api-Version` is probed
     the same way (fallback `2026-10-16`).
   - Adapter-count assertion unchanged.
   - No test, smoke or CI step calls WAM or `login.microsoftonline.com`.
2. **Judging artifact.** `build.fsx gate` on all tier-1 RIDs.
3. **Failure control.** A live M365 check needs the owner's broker account; it is reported as
   external and is not required. Never suppress a warning.
4. **Out of scope.** The broker chain and backends (0019, 0019a). The dashboard M365 panel (0020); `debug` (0021);
   non-Windows M365 credentials.
5. **Evidence plan.** A rule -> test table; fake-broker transcript of target traffic; optional owner-run live
   transcript of one Messages and one Responses request through the M365 target (dated; status and model only).
6. **Mergeable alone.** Yes.

## Refine before activation

- The fixture-mode target addressing item from 0006, if M365 and Copilot differ.
