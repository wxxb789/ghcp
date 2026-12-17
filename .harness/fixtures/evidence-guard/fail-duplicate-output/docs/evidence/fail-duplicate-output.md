## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `one` | `.harness/Fixture.fs:1` changes the value | `harness:fixture.case` | [red](fail-duplicate-output/mutations/one.red.txt) | [green](fail-duplicate-output/mutations/one.green.txt) | red |
| `two` | `.harness/Fixture.fs:1` changes the value | `harness:fixture.case` | [red](fail-duplicate-output/mutations/two.red.txt) | [green](fail-duplicate-output/mutations/two.green.txt) | red |
