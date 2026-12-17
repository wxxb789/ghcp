# 0013 - Multi-account hostname routing, GHE, account registry

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0012 accepted
Design: [docs/design.md](../docs/design.md) (decision 8), [security](../docs/design/security.md) (421, token origins)
Parity rows: hostname account selection (default alias, `127.0.0.1` alias, dedicated `*.localhost`), 421, per-target
partitioning, account management transaction + journal, legacy single-account migration, GHE (`--ghe-domain/--ghe`,
`gheDomain`), `--github-token`/`--ghe-domain` rejected with `accountRouting`.
Reference: ghc-proxy `src/lib/{account-routing,account-management-transaction}.ts`, `src/accounts/*`,
`src/state/account-runtime.ts`, `src/clients/ghe-domain.ts`, `src/start.ts#setupRoutedAccounts`, `CONCEPTS.md` (Routing).

## Intended advance

One ghcp process serves several GitHub accounts side by side, selected deterministically by
hostname, with crash-safe account mutations. GHE Cloud users are supported.

## Provisional contract

1. **Observable pass condition.**
   - Selection rules from CONCEPTS.md hold: forwarded host is ignored, and 421 comes before any
     upstream call.
   - Two mock accounts never share tokens, catalog, cooldowns or queue slots (asserted).
   - A fault injected at each journal step rolls back to the prior state.
   - Migration happens only for exactly-one-account stores.
   - GHE URL derivation and `.ghe.com` validation match ghc-proxy.
   - `--github-token` and `--ghe-domain` with routing fail startup with ghc-proxy's messages.
   - The routing config and credentials written by ghcp validate against ghc-proxy's schema
     (schema-compatible, not file-shared).
   - `ConfigFileStore` (moved from 0004; ghc-proxy `config.ts:241-310`): `UpdateFieldAsync(key, update,
     failOnReadError)`, atomic owner-only write, 2-space indent, no trailing newline, key order kept, new key appended,
     absent result removes the key, in-process writes serialized, `failOnReadError` leaves the file unchanged.
     Open items to refine here: (a) number formatting: keep unknown values' lexemes (`1.0`, `1e2`,
     `12345678901234567890`, string escapes) or normalize like `JSON.stringify(JSON.parse(...))` (then a delta is
     not needed, the other way it is); (b) the `m365` merge path (`config.ts:296-301`) re-parses with ghc-proxy's
     schema, which strips unknown sub-keys and would drop 0019b's `authBackends`; specify a merge that keeps them.
   - `accountRouting` routing and `gheDomain` application replace 0004's refusals.
2. **Judging artifact.** `build.fsx gate`.
3. **Failure control.** Any divergence from ghc-proxy's JSON schema is listed in parity-matrix.md
   deltas, with `import-ghc-proxy` updated to match.
4. **Out of scope.** Dashboard account UI (0018); M365 (0019, 0019a, 0019b).
5. **Evidence plan.** A rule -> test table; fault-injection matrix.
6. **Mergeable alone.** Yes.
