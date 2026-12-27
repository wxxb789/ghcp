# 0022 - Benchmark: ghc-proxy baseline, equivalence check, full metric matrix

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0011a, 0011b, 0011c, 0012 and 0016a accepted (all scenario paths, routing/policies, queue and observability in place)
Design: [performance](../docs/design/performance.md) (all sections)
Parity rows: none (measurement); replaces ghc-proxy `scripts/benchmarks/tokenizer-cost.ts`.

## Intended advance

The first honest ratio table. ghcp is compared with ghc-proxy (Node and Bun) on M1-M7 x S1-S7,
under the fairness rules, with verified-equivalent upstream traffic, using reproducible F#
commands.

## Provisional contract

1. **Observable pass condition.**
   - `bench baseline-setup` installs the pinned ghc-proxy.
   - The mock's TLS front lets unmodified ghc-proxy start under Node (`NODE_USE_ENV_PROXY=1`, no
     `--proxy-env`) and Bun, and ghcp uses the same front via `GHCP_USE_ENV_PROXY=1` +
     `GHCP_EXTRA_CA_CERTS` on all three tier-1 OSes. Otherwise the documented fallback is used and
     labeled.
   - Both sides run in the isolated environment of fairness rule 3. The result JSON lists the
     redirected variables and which absolute VS Code candidates exist on the host; a headline host
     lists none.
   - `bench equivalence` passes for S1-S7: canonical upstream bodies and header sets are equal,
     with normalization limited to `bench/scenarios/known-deltas.json`, which has one entry per
     parity-matrix delta row tagged `bytes: upstream` or `client` (`self-test` fails if the ids
     differ). Chat scenarios normalize only `chat-token-field`; every other entry is `exclude`.
   - `deprecated-field-guard --captures` passes on the ghcp side of every scenario's mock capture.
   - M4 is collected via `--runtime-stats` snapshots for ghcp and `--trace-gc` for Node;
     `bench micro` reports `[MemoryDiagnoser]` bytes/op.
   - `bench macro/cold-start/size/report` produce result JSON with fingerprint, pinned settings,
     bootstrap CIs and floor labels, and `docs/perf/report.md` shows measured vs predicted per cell.
   - `bench micro` runs under JIT and NativeAOT.
   - `bench.yml` runs and uploads results.
2. **Judging artifact.** `bench/results/*.json`, `docs/perf/report.md`, the `bench.yml` run.
3. **Failure control.** A metric that cannot be measured comparably is n/a with the reason. An
   equivalence mismatch blocks that scenario's ratio. No tuning in this goal.
4. **Out of scope.** Optimization (0023).
5. **Evidence plan.** The report with spread and CIs; reproduction commands; deviation list.
6. **Mergeable alone.** Yes.

## Refine before activation

- Which ghc-proxy version to pin (latest release vs 0.12.5) and which quiet machine produces the
  headline numbers.
