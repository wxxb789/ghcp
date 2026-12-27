# 0020 - M365 dashboard panel

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0018, 0019a, 0019b and 0019c accepted
Design: D7, D15-D17 in [docs/design.md](../docs/design.md)
Parity rows: Accounts -> M365 panel (probe once per page load on first Accounts visit, sign-in, register, endpoint picker,
custom HTTPS endpoint, hostname).
Reference: ghc-proxy `ui/src/lib/m365-*.svelte.ts`, `ui/src/views/accounts/*`, `docs/design/dashboard-observability.md` (Accounts).

## Intended advance

The M365 target can be onboarded and configured entirely from the dashboard, as in ghc-proxy.

## Provisional contract

1. **Observable pass condition.** `ui-e2e` with fake backends (`IM365TokenBroker` fakes enabled in the
   e2e host by a test-only switch that is absent from release builds; no helper process) shows:
   - auto-probe runs exactly once per page load and never on a Live poll;
   - sign-in and register flows (sign-in is the only path that opens the WAM picker, via
     `IM365TokenBroker.SignInAsync`);
   - endpoint selection and custom-endpoint validation errors;
   - removal of the M365 target;
   - the active backend (`winrt`/`msal`) and backend A's install state from
     `IM365TokenBroker.GetInstallState` (not installed, installing, installed, failed with cause) are
     displayed. Fallback after a fake B failure shows `msal` without a reload.
   - Vitest suites pass.
2. **Judging artifact.** `build.fsx gate --group ui`.
3. **Failure control.** No new server routes.
4. **Schema handoff from 0019c.** 0019c regenerates the existing `dashboard-accounts`,
   `dashboard-models` and `dashboard-overview` schemas for the M365 `upstream`/identity/tenant and
   `not_applicable` value sets without adding a new schema file (0016c `DashboardContractCatalog`
   stays at 10). 0020 adds `dashboard-m365.schema.json`, regenerates the TS client, and updates the
   catalog pin from 10 to 11.
5. **Out of scope.** Backend changes.
6. **Evidence plan.** A flow -> test table.
7. **Mergeable alone.** Yes.
