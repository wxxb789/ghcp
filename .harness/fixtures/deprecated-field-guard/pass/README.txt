[pass fixture for `deprecated-field-guard`: these three files are the only scanned inputs.

- `tests/.../clean.out.chat.json` is a clean expected-upstream request.
- `bench/scenarios/s1/upstream.chat.{json,oracle.json}` are the checked-in scenario pair; the oracle
  carries `max_tokens` and `prompt_cache_retention`, so scanning it would fail the case.
- `tests/.../legacy.oracle.out.chat.json` declares the wire in its name AND is an oracle file: the
  `.oracle.` exclusion must win over the wire suffix, or its `max_tokens` fails the case.]

The `fail-*` trees next to this one cover a listed field in a fixture, a listed field in a capture and
the zero-file finding. Run `self-test --filter deprecated-field-guard.pass` to see this case alone.
