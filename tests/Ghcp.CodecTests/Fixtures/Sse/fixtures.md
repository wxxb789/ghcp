# Sse fixtures

Each `<case>.sse` is a byte-exact server-sent events stream; `<case>.expect.json` lists the frames the
dispatched stream must produce, in order, with `null` for an absent `event`, `id` or `retry`.

`*.sse` files are marked `-text` in `.gitattributes` so `crlf-frames.sse` keeps its CRLF bytes.

| Case | Covers |
|---|---|
| `lf-frames` | LF line endings, multi-line `data` joined with `\n`, a frame without `event`/`id` |
| `crlf-frames` | The same events delivered with CRLF line endings |
| `multiline-data` | `retry`, an ignored unknown field, `data:` with no space, an empty `data` line |
| `comments` | Comment-only dispatches are skipped, comments before and between frames |
