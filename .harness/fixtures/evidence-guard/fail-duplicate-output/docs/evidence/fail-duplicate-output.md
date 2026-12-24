## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `one` | `.harness/Fixture.fs:1` changes the value | `harness:fixture.case` | [red](fail-duplicate-output/mutations/one.red.json) | [green](fail-duplicate-output/mutations/one.green.json) | red |
| `two` | `.harness/Fixture.fs:1` changes the value | `harness:fixture.case` | [red](fail-duplicate-output/mutations/two.red.json) | [green](fail-duplicate-output/mutations/two.green.json) | red |
