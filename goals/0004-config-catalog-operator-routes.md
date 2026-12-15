# 0004 - Config pipeline, model catalog, operator routes

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0003 accepted
Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (config M + N), [aot-and-dependencies](../docs/design/aot-and-dependencies.md), [security](../docs/design/security.md) (overrides)
Parity rows: `config.json` pipeline, `GET /`, `GET /health`, `GET /models` root+v1, `GET /token`, `GET /usage`,
`check-usage`, model catalog, VS Code version header (remote + local probe), `--verbose`, startup banner, graceful drain.
Reference: ghc-proxy `src/lib/config.ts`, `src/state/model-cache.ts`, `src/routes/{models,token,usage}/`, `src/check-usage.ts`,
`src/clients/vscode-client.ts`, `src/cli/startup-banner.ts`, `src/start.ts`, `docs/design/state-and-config.md`.

## Intended advance

ghcp is configured exactly like ghc-proxy (same `config.json` keys, CLI flags, env), lists models,
and exposes the operator routes, with config resolved once into a validated `GhcpOptions`.

## Provisional contract

1. **Observable pass condition.**
   - A table-driven test per key shows CLI > env > file > default precedence, with invalid values
     failing startup and the key named in the message.
   - Unknown `config.json` keys survive a ghcp write, byte-identical in value.
   - `/models` and `/v1/models` return the mock catalog in OpenAI list shape.
   - `/health` returns the ghc-proxy fields.
   - `/token` and `/usage` return 403-equivalent refusals to a non-loopback peer (match ghc-proxy's
     status).
   - Editor version resolves remote-first, then the local probe through
     `IExternalProcessLauncher`, then the constant (tests for each branch; overrides honored).
   - SIGINT during an S2 stream lets the stream complete and the process exit 0 within the drain
     timeout.
   - The banner prints only after bind.
2. **Judging artifact.** `build.fsx gate` and CI on tier-1 RIDs.
3. **Failure control.** Where ghc-proxy's exact status or shape is unclear, follow its tests and
   record the choice in parity-matrix.md.
4. **Out of scope.** Model rewrites/policies (0011); multi-account (0013).
5. **Evidence plan.** A key -> test table; resolved-options dump from `--verbose` with no secrets.
6. **Mergeable alone.** Yes.
