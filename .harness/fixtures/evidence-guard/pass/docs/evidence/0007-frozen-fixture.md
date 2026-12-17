## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `arrow` | `.harness/Fixture.fs:1` swaps an ` -> ` arm | `harness:fixture.arrow` | [red](mutations/arrow.red.txt) | [green](mutations/arrow.green.txt) | red |
| `stale` | `.harness/Fixture.fs:1` carries a stale old line | `harness:fixture.stale` | [red](mutations/stale.red.txt) | [green](mutations/stale.green.txt) | red |
| `pending` | not run | `harness:fixture.pending` | not run | not run | not run |
