# 0004 - Config pipeline, model catalog, operator routes

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0003 accepted
Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (config M + N), [aot-and-dependencies](../docs/design/aot-and-dependencies.md), [security](../docs/design/security.md) (overrides, env proxy switch); D11 in [design.md](../docs/design.md)
Parity rows: `config.json` pipeline, `GET /`, `GET /health`, `GET /models` root+v1, `GET /token`, `GET /usage`,
`check-usage`, model catalog, VS Code version header (remote + local probe), `--verbose`, startup banner, graceful drain,
`start --proxy-env` / `GHCP_USE_ENV_PROXY=1` (this goal owns `UpstreamProxyMode`).
Reference: ghc-proxy `src/lib/config.ts`, `src/state/model-cache.ts`, `src/routes/{models,token,usage}/`, `src/check-usage.ts`,
`src/clients/vscode-client.ts`, `src/cli/startup-banner.ts`, `src/start.ts`, `docs/design/state-and-config.md`.

## Intended advance

ghcp is configured exactly like ghc-proxy (same `config.json` keys, CLI flags, env), lists models,
and exposes the operator routes, with config resolved once into a validated `GhcpOptions`.

## Provisional contract

1. **Observable pass condition.**
   - A table-driven test per key shows CLI > env > file > default precedence.
   - Config resilience matches ghc-proxy (D11):
     - invalid `accountRouting` or `m365` sections and an invalid `--port` fail startup with the
       key named;
     - every other invalid `config.json` field, or invalid numeric CLI flag, logs a warning
       naming the key and uses that field's default while valid sibling fields are kept;
     - a non-object `config.json` warns and uses all defaults.
   - Unknown `config.json` keys survive a ghcp write, byte-identical in value.
   - `/models` and `/v1/models` return ghc-proxy's dual shape:
     - per model: `id`, `object:"model"`, `type:"model"`, `created:0`, `created_at` (epoch
       ISO), `owned_by` (vendor), `display_name`;
     - top level: `object:"list"`, `data`, `has_more:false`;
     - a request on an empty cache lazy-loads the catalog first (test with a cold cache).
   - `/health` returns the ghc-proxy fields.
   - `/token` and `/usage` return 403-equivalent refusals to a non-loopback peer (match ghc-proxy's
     status).
   - Editor version: remote and local probes run in parallel, and the remote value wins over
     local, which wins over the constant. The local probe is `code`/`code-insiders --version`
     through `IExternalProcessLauncher`, then ghc-proxy's `package.json` candidate list through
     `IEditorInstallProbe` (per-OS fixture roots). There is a test for each branch, and overrides
     are honored.
   - `--proxy-env` and `GHCP_USE_ENV_PROXY=1` both set `UpstreamProxyMode=Environment`. With it,
     startup calls to a non-loopback test host go through `mock --connect-proxy` (its tunnel log
     records the target) and `NO_PROXY` hosts do not; without it, `HTTPS_PROXY` is ignored and the
     stub records nothing. `mock --connect-proxy` (plain HTTP `CONNECT`, no TLS) lands here.
   - SIGINT during an S2 stream lets the stream complete and the process exit 0 within the drain
     timeout.
   - The banner prints only after bind.
2. **Judging artifact.** `build.fsx gate` and CI on tier-1 RIDs.
3. **Failure control.** Where ghc-proxy's exact status or shape is unclear, follow its tests and
   record the choice in parity-matrix.md.
4. **Out of scope.** Model rewrites/policies (0011); multi-account (0013).
5. **Evidence plan.** A key -> test table; resolved-options dump from `--verbose` with no secrets.
6. **Mergeable alone.** Yes.
