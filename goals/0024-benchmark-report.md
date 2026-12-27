# 0024 - Final benchmark report vs ghc-proxy (owner gate)

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0023 accepted and every P0/P1 goal (0001-0021, including 0019a, 0019b and 0019c) accepted
Tracking note (2026-12-24, owner decision): PR #25 paused the tier-1 `osx-arm64` leg because GitHub-hosted
macOS runner capacity is insufficient. The owner keeps `docs/design.md` decision 2 as the target, so this
goal's macOS coverage is currently unproven. Before this goal claims a verified macOS artifact, revert the
`ci.yml` tier-1 matrix line and the matching `WorkflowGuard` RID relaxation, and re-run this report on a head
that includes the restored leg; until then the report says macOS is not covered.
Design: [performance](../docs/design/performance.md), [parity-matrix](../docs/design/parity-matrix.md)

## Intended advance

A publishable, reproducible comparison with ghc-proxy, measured on the parity-complete release
candidate. It covers every metric and scenario with both baselines, shows target, prediction and
result side by side, and gives an honest account of where 100x holds and where it is physically
unreachable.

## Provisional contract

1. **Observable pass condition.**
   - `docs/perf/report.md` is rendered from one interleaved result set on the release-candidate
     commit. Every cell has CIs and floor labels, or n/a with a reason.
   - `bench equivalence` passes for all scenarios.
   - The report includes the machine fingerprint and reproduction commands.
   - A parity-completeness table links every P0/P1 row to its accepted goal (generated, and
     checked by a harness script for missing rows).
2. **Judging artifact.** The report, its result JSON, and an operator re-run that reproduces the
   headline ratios within their CIs.
3. **Failure control.** If the operator's re-run falls outside the CIs, the report states both and a
   follow-up goal investigates. Numbers are never hand-edited.
4. **Out of scope.** Further optimization.
5. **Evidence plan.** Report + JSON + reproduction transcript.
6. **Mergeable alone.** Yes. **Human gate:** final acceptance is the owner's review of the report;
   the agent's run ends at the verifiable handoff.
