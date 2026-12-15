# 0023 - Performance tuning toward the 100x targets

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0022 accepted
Design: [performance](../docs/design/performance.md)

## Intended advance

Close the gap between 0022's measured ratios and the targets on proxy-owned metrics, using profiles
and micro benchmarks, without breaking parity.

## Provisional contract

1. **Observable pass condition.** For each metric and scenario below target in 0022, either:
   - `bench compare` shows an improvement whose 95% CI excludes zero, with the cause identified
     (profile or allocation trace attached); or
   - a measured physical floor (for example, the loopback hop cost measured directly) explains why
     the target is unreachable.
   - In both cases `bench equivalence` still passes, the full gate is green, and AOT warnings
     stay at 0.
2. **Judging artifact.** A new `bench/results` set and the compare report against 0022.
3. **Failure control.**
   - No benchmark-specific code paths.
   - No weakening of fidelity, security or observability for speed.
4. **Out of scope.** New features.
5. **Evidence plan.** A before/after table per metric; profiles; rejected experiments.
6. **Mergeable alone.** Yes.

## Refine before activation

- Pick targets from 0022's actual gaps. Split the goal if more than about 3 independent hot paths
  need work.
