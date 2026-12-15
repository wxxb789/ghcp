# 0006 - Claude Code on Claude models: native Messages, count_tokens, error dialects

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0005 accepted
Design: [canonical-ir sections 3, 5, 6](../docs/design/canonical-ir.md), [parity-matrix](../docs/design/parity-matrix.md) (status table), D3 in [design.md](../docs/design.md)
Parity rows: `POST /v1/messages` (native), `POST /v1/messages/count_tokens`, native sanitizers, error dialects,
unknown-path 404 `not_found_error`, header profile + markers (messages).
Reference: ghc-proxy `src/routes/messages/{handler,strategies/native-messages,count-tokens-handler}.ts`,
`src/transform/{sanitize,beta-headers}.ts`, `src/core/capi/subagent-marker.ts`, `src/lib/{tokenizer,error,error-dialect}.ts`,
`docs/messages-routing-and-translation.md` (Native Messages Path), `docs/design/error-handling.md`.

## Intended advance

Claude Code works through ghcp on every model advertising native `/v1/messages`, with all native
sanitizers expressed as `CopilotMessagesWire` patch ops. Every route answers errors in its own
dialect, and `count_tokens` matches ghc-proxy.

## Provisional contract

1. **Observable pass condition.**
   - Each native sanitizer in the reference doc has a CodecTests fixture (JIT and AOT) producing
     the expected upstream body.
   - S3/S4 run as `passthrough-patched`.
   - Error-dialect tests cover every `ProxyError.Kind` on a Messages and an OpenAI route, including
     `translation_error` with `code`.
   - An unknown path returns `404 not_found_error` with ghc-proxy's message.
   - `count_tokens` equals ghc-proxy's value exactly on >= 30 checked-in cases spanning text,
     tools, images and built-in toolsets.
   - Models without native Messages get a 400 "not yet supported" until 0007 (removed there).
   - Tokenizer: 0 AOT warnings, and the binary-size delta is recorded (D3).
2. **Judging artifact.** `build.fsx gate`; fixture trees; size delta in the report.
3. **Failure control.** Any AOT warning from `Microsoft.ML.Tokenizers` switches to the in-repo rank
   reader. No suppression.
4. **Out of scope.** Translation to Chat/Responses; routing policies; queue.
5. **Evidence plan.** A sanitizer -> fixture table; tokenizer parity table; size delta.
6. **Mergeable alone.** Yes.

## Refine before activation

- Re-read the native sanitizer list at the reference commit (it moves with upstream probes).
