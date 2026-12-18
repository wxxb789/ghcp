const root = process.argv[2] ?? 'Q:/repos/ghc-proxy'
const { parseOpenAIChatPayload } = await import(root + '/src/ingest/validation/openai-chat.ts')
const u = c => ({ role: 'user', content: c })
const cases = {
  'order-model-topk': { model: '', messages: [u('x')], top_k: 1 },
  'order-msg-content-topk': { model: 'm', messages: [{ role: 'user', content: {} }], top_k: 1 },
  'order-temp-topk': { model: 'm', messages: [u('x')], temperature: 3, top_k: 1 },
  'order-toolchoice-undeclared-topk': { model: 'm', messages: [u('x')], tool_choice: { type: 'function', function: { name: 'z' } }, top_k: 1 },
  'toolchoice-name-empty-raw': { model: 'm', messages: [u('x')], tool_choice: { type: 'function', function: { name: '' } } },
  'toolchoice-type-missing': { model: 'm', messages: [u('x')], tool_choice: { function: { name: 'f' } } },
  'toolchoice-type-string': { model: 'm', messages: [u('x')], tool_choice: { type: 'x', function: { name: 'f' } } },
  'toolchoice-number': { model: 'm', messages: [u('x')], tool_choice: 1 },
  'stop-bool': { model: 'm', messages: [u('x')], stop: true },
  'seed-bool': { model: 'm', messages: [u('x')], seed: true },
  'logit-bias-array': { model: 'm', messages: [u('x')], logit_bias: [1] },
  'logit-bias-badkey-and-value': { model: 'm', messages: [u('x')], logit_bias: { a: 101 } },
  'logit-bias-badkey-valid-value': { model: 'm', messages: [u('x')], logit_bias: { '-1': 1 } },
  'content-array-empty': { model: 'm', messages: [u([])] },
  'content-part-null': { model: 'm', messages: [u([null])] },
  'content-part-array': { model: 'm', messages: [u([[]])] },
  'tool-extra': { model: 'm', messages: [u('x')], tools: [{ type: 'function', function: { name: 'f', parameters: {} }, extra: 1 }] },
  'tools-null-choice': { model: 'm', messages: [u('x')], tools: null, tool_choice: { type: 'function', function: { name: 'f' } } },
  'temp-nan': { model: 'm', messages: [u('x')], temperature: 1e400 },
  'max-tokens-huge-neg': { model: 'm', messages: [u('x')], max_tokens: -9007199254740992 },
  'tool-choice-empty-obj': { model: 'm', messages: [u('x')], tool_choice: {} },
}
for (const [name, body] of Object.entries(cases)) {
  try {
    parseOpenAIChatPayload(structuredClone(body))
    console.log(name, 'OK')
  } catch (e) {
    const d = e?.body?.error?.details
    console.log(name, 'ERR', d?.length, JSON.stringify(d))
  }
}
