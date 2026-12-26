# 0018 - Dashboard UI: Accounts, Models, Behavior

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0017 accepted
Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (views over one generated client); D7
Parity rows: Accounts view (GitHub device auth, default, remove), Models view (catalog, routing decisions, prices,
target picker, copy endpoint), Behavior view (config, path order, effect counters).
Reference: ghc-proxy `ui/src/views/{Accounts,Models,Behavior}.svelte` and subfolders, `ui/src/lib/{account-actions,device-auth}.svelte.ts`.

## Intended advance

All non-M365 dashboard views reach ghc-proxy parity, including starting a GitHub device flow from
the browser and switching the default account.

## Provisional contract

1. **Observable pass condition.**
   - Each view has its own Vitest suite.
   - `ui-e2e` scenarios against the mock pass in both themes:
     - a device-auth flow completes;
     - the default account switches;
     - a non-default account is removed;
     - the model picker works per target;
     - Behavior counters increase after scripted traffic.
2. **Judging artifact.** `build.fsx gate --group ui`; PR CI.
3. **Failure control.** Mutations go only through 0016a/0016b/0016c endpoints.
4. **Out of scope.** M365 panel (0020).
5. **Evidence plan.** A view -> test table.
6. **Mergeable alone.** Yes.
