const root = process.argv[2] ?? 'Q:/repos/ghc-proxy'
const { parseOpenAIChatPayload } = await import(root + '/src/ingest/validation/openai-chat.ts')
const u = c => ({ role: 'user', content: c })
const cases = {
  'msg-content-bad-only': { model: 'm', messages: [{ role: 'user', content: {} }] },
  'msg-content-bad-topk': { model: 'm', messages: [{ role: 'user', content: {} }], top_k: 1 },
  'msg-role-bad-topk': { model: 'm', messages: [{ role: 'x', content: 'a' }], top_k: 1 },
  'msg-tool-no-id-topk': { model: 'm', messages: [{ role: 'tool', content: 'a' }], top_k: 1 },
  'temp-bad-topk': { model: 'm', messages: [u('x')], temperature: 3, top_k: 1 },
  'name-bad-topk': { model: 'm', messages: [{ role: 'user', content: 'x', name: 1 }], top_k: 1 },
  'model-bad-topk': { model: '', messages: [u('x')], top_k: 1 },
  'topk-plus-toolchoice-ok': { model: 'm', messages: [u('x')], tools: [{ type: 'function', function: { name: 'f', parameters: {} } }], tool_choice: { type: 'function', function: { name: 'z' } }, top_k: 1 },
  'toolchoice-name-empty-topk': { model: 'm', messages: [u('x')], tool_choice: { type: 'function', function: { name: '' } }, top_k: 1 },
  'toolchoice-declared-empty-name': { model: 'm', messages: [u('x')], tools: [{ type: 'function', function: { name: '', parameters: {} } }], tool_choice: { type: 'function', function: { name: '' } } },
  'content-part-empty-name': { model: 'm', messages: [u([{ type: 'text', text: 1 }])] },
}
for (const [name, body] of Object.entries(cases)) {
  try {
    parseOpenAIChatPayload(structuredClone(body))
    console.log(name, 'OK')
  } catch (e) {
    console.log(name, 'ERR', JSON.stringify(e?.body?.error?.details))
  }
}
