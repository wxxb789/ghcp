## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `arrow` | `.harness/Fixture.fs:1` swaps an ` -> ` arm | `harness:fixture.arrow` | [red](0007-frozen-fixture/mutations/arrow.red.txt) | [green](0007-frozen-fixture/mutations/arrow.green.txt) | red |
| `stale` | `.harness/Fixture.fs:1` carries a stale old line | `harness:fixture.stale` | [red](0007-frozen-fixture/mutations/stale.red.txt) | [green](0007-frozen-fixture/mutations/stale.green.txt) | red |
| `pending` | not run | `harness:fixture.pending` | not run | not run | not run |
