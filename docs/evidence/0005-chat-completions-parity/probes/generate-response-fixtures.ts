// Response fixture oracle generator for Goal 0005 (ghc-proxy a2ace26, Bun 1.4.5).
// Usage: bun run generate-response-fixtures.ts Q:/repos/ghc-proxy Q:/repos/ghcp-wt/g0005
import fs from 'node:fs'
import path from 'node:path'

const root = process.argv[2] ?? 'Q:/repos/ghc-proxy'
const repo = process.argv[3] ?? 'Q:/repos/ghcp-wt/g0005'
const { events } = await import(root + '/node_modules/fetch-event-stream/esm/mod.js')
const { OpenAIChatAdapter } = await import(root + '/src/adapters/openai-chat-adapter.ts')
const { createChatCompletionsStrategy } = await import(root + '/src/routes/chat-completions/strategy.ts')
const { runStrategy } = await import(root + '/src/lib/execution-strategy.ts')
const { sseAdapter } = await import(root + '/src/lib/sse-adapter.ts')

const frame = delta => JSON.stringify({ id: 'x', object: 'chat.completion.chunk', created: 1, model: 'm', choices: [{ index: 0, delta, finish_reason: null, logprobs: null }] })
const sse = frames => frames.map(f => (f.startsWith('{') ? 'data: ' + f + '\n\n' : f)).join('')
const done = 'data: [DONE]\n\n'
const baseChoice = extra => ({ index: 0, finish_reason: 'stop', logprobs: null, message: { role: 'assistant', content: 'ok' }, ...extra })
const resp = (extra = {}) => ({
  id: 'x', object: 'chat.completion', created: 1, model: 'm', system_fingerprint: 'fp', usage: { prompt_tokens: 1, completion_tokens: 2, total_tokens: 3 },
  choices: [baseChoice()], ...extra,
})

const cases = []
const add = (name, requestStream, upstreamKind, upstreamText, meta = {}) =>
  cases.push({ name, requestStream, upstreamKind, upstreamText, meta })

// Non-stream JSON cases
add('nonstream-extra', false, 'json', JSON.stringify(resp({ extra_root: 1, choices: [baseChoice({ extra_choice: 2, message: { role: 'assistant', content: 'ok', reasoning_text: 'think', extra_message: 3, tool_calls: [{ id: 't', type: 'function', function: { name: 'f', arguments: '{}', extra: 1 } }] } })] })))
add('nonstream-developer-role', false, 'json', JSON.stringify(resp({ choices: [{ index: 0, finish_reason: 'stop', logprobs: null, message: { role: 'developer', content: 'hi', reasoning_text: 'r' } }] })))
add('nonstream-tool-calls-null', false, 'json', JSON.stringify(resp({ choices: [{ index: 0, finish_reason: 'stop', logprobs: null, message: { role: 'assistant', content: 'ok', tool_calls: null } }] })))
add('nonstream-tool-calls-empty', false, 'json', JSON.stringify(resp({ choices: [{ index: 0, finish_reason: 'stop', logprobs: null, message: { role: 'assistant', content: 'ok', tool_calls: [] } }] })))
add('nonstream-tool-calls-false', false, 'json', JSON.stringify(resp({ choices: [{ index: 0, finish_reason: 'stop', logprobs: null, message: { role: 'assistant', content: 'ok', tool_calls: false } }] })))
add('nonstream-tool-calls-zero', false, 'json', JSON.stringify(resp({ choices: [{ index: 0, finish_reason: 'stop', logprobs: null, message: { role: 'assistant', content: 'ok', tool_calls: 0 } }] })))
add('nonstream-tool-calls-empty-string', false, 'json', JSON.stringify(resp({ choices: [{ index: 0, finish_reason: 'stop', logprobs: null, message: { role: 'assistant', content: 'ok', tool_calls: '' } }] })))
add('nonstream-minimal', false, 'json', JSON.stringify({ id: 'x', object: 'chat.completion', created: 1, model: 'm', choices: [{ index: 0, message: { role: 'assistant', content: 'ok' } }] }))
add('nonstream-multi-choice', false, 'json', JSON.stringify(resp({ usage: null, choices: [
  { index: 0, finish_reason: null, logprobs: { content: [{ token: 'a', logprob: -1 }] }, message: { role: 'assistant', content: [{ type: 'text', text: 'a' }], tool_calls: [] } },
  { index: 1, finish_reason: 'stop', logprobs: null, message: { role: null, content: null } },
] })))
add('nonstream-null-content', false, 'json', JSON.stringify(resp({ system_fingerprint: null, choices: [{ index: 0, finish_reason: 'length', logprobs: null, message: { role: 'assistant', content: null, tool_calls: null } }] })))
add('nonstream-empty-choices', false, 'json', JSON.stringify(resp({ choices: [] })))
add('nonstream-nochoices', false, 'json', JSON.stringify({ id: 'x' }), {
  delta: {
    id: 'chat-response-no-choices',
    patch: [{ op: 'replace', path: '', value: { error: { message: 'upstream response body has no choices', type: 'error' } } }],
  },
  clientFormat: 'json',
  clientStatus: 500,
})

// Stream cases
add('stream-basic', true, 'sse', sse([frame({ content: 'a' }), frame({ content: 'b' })]) + done)
add('stream-extra-keys', true, 'sse', sse([
  JSON.stringify({ id: 'x', object: 'chat.completion.chunk', created: 1, model: 'm', extra_root: 1, choices: [{ index: 0, delta: { content: 'a', extra_delta: 1, role: 'assistant', reasoning_text: 'r', tool_calls: [{ id: 't', function: { name: 'f', arguments: '{}', extra: 1 } }] }, finish_reason: null, logprobs: null, extra_choice: 2 }] }),
  done,
]))
add('stream-role-developer', true, 'sse', sse([frame({ role: 'developer', content: 'a' }), done]))
add('stream-role-empty', true, 'sse', sse([frame({ role: '', content: 'a' }), done]))
add('stream-role-null', true, 'sse', sse([frame({ role: null, content: 'a' }), done]))
add('stream-role-false', true, 'sse', sse([frame({ role: false, content: 'a' }), done]))
add('stream-role-zero', true, 'sse', sse([frame({ role: 0, content: 'a' }), done]))
add('stream-role-array', true, 'sse', sse([frame({ role: [], content: 'a' }), done]))
add('stream-role-assistant', true, 'sse', sse([frame({ role: 'assistant', content: 'a' }), done]))
add('stream-delta-primitive', true, 'sse', sse([
  frame(5),
  frame({ content: 'ok' }),
  done,
]))
add('stream-meta', true, 'sse', 'id: 7\nevent: message\n: comment\nretry: 5\ndata: ' + frame({ role: 'developer', content: 'ok', reasoning_text: 'r', tool_calls: null }) + '\n\ndata:\n\n' + done)
add('stream-multidata', true, 'sse', 'data: {"id":"x",\ndata: "choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":null,"logprobs":null}]}\n\n' + done)
add('stream-id-string-empty', true, 'sse', 'id:\nevent: message\ndata: ' + frame({ content: 'a' }) + '\n\n' + done)
add('stream-crlf', true, 'sse', 'data: ' + frame({ content: 'a' }) + '\r\n\r\n' + done.replace(/\n/g, '\r\n'))
add('stream-unprojectable-nonjson', true, 'sse', 'data: ' + frame({ content: 'ok' }) + '\n\ndata: not-json\n\ndata: ' + frame({ content: 'after' }) + '\n\n' + done)
add('stream-unprojectable-nochoices', true, 'sse', 'data: ' + frame({ content: 'ok' }) + '\n\ndata: {"id":"y"}\n\ndata: ' + frame({ content: 'after' }) + '\n\n' + done)
add('stream-unprojectable-deltanull', true, 'sse', 'data: ' + frame({ content: 'ok' }) + '\n\ndata: {"id":"y","choices":[{"index":0,"delta":null,"finish_reason":null,"logprobs":null}]}\n\ndata: ' + frame({ content: 'after' }) + '\n\n' + done)
add('stream-unprojectable-deltamissing', true, 'sse', 'data: ' + frame({ content: 'ok' }) + '\n\ndata: {"id":"y","choices":[{"index":0,"finish_reason":null,"logprobs":null}]}\n\ndata: ' + frame({ content: 'after' }) + '\n\n' + done)
add('stream-unprojectable-root-array', true, 'sse', 'data: ' + frame({ content: 'ok' }) + '\n\ndata: []\n\ndata: ' + frame({ content: 'after' }) + '\n\n' + done)
add('stream-unprojectable-choice-number', true, 'sse', 'data: ' + frame({ content: 'ok' }) + '\n\ndata: {"id":"y","choices":[5]}\n\ndata: ' + frame({ content: 'after' }) + '\n\n' + done)
add('stream-json-body', true, 'json', JSON.stringify(resp()))
add('stream-empty-body', true, 'sse', '')
add('stream-done-only', true, 'sse', done)

async function runOracle(requestStream, upstreamText, upstreamKind) {
  const adapter = new OpenAIChatAdapter()
  const payload = { model: 'm', messages: [{ role: 'user', content: 'x' }], stream: requestStream }
  const plan = adapter.toCapiPlan(payload)
  const client = {
    async createChatCompletions(p) {
      const headers = upstreamKind === 'json' ? { 'content-type': 'application/json' } : { 'content-type': 'text/event-stream' }
      const response = new Response(upstreamText, { status: 200, headers })
      if (p.stream === true) {
        async function* chunks() {
          for await (const event of events(response)) {
            yield event
          }
        }
        return chunks()
      }
      return await response.json()
    },
  }
  const signal = new AbortController().signal
  const strategy = createChatCompletionsStrategy(client, adapter, plan, signal)
  const result = await runStrategy(strategy, { signal, cleanup: () => {} })
  if (result.kind === 'json') {
    return { format: 'json', value: result.data, text: JSON.stringify(result.data) }
  }
  const items = []
  for await (const item of sseAdapter(result.generator)) {
    items.push(item.toSSE())
  }
  return { format: 'sse', value: items, text: items.join('') }
}

const outDir = path.join(repo, 'tests', 'Ghcp.CodecTests', 'Fixtures', 'CopilotChatWire', 'response')
fs.mkdirSync(outDir, { recursive: true })

let failures = 0
for (const testCase of cases) {
  const { name, requestStream, upstreamKind, upstreamText, meta: extra } = testCase
  let oracle
  try {
    oracle = await runOracle(requestStream, upstreamText, upstreamKind)
  } catch (error) {
    console.error('ORACLE FAILED', name, String(error))
    failures++
    continue
  }
  const clientText = extra?.clientFormat === 'json'
    ? JSON.stringify(extra.delta.patch[0].value)
    : oracle.text
  const clientFormat = extra?.clientFormat ?? (requestStream ? 'sse' : (oracle.format === 'json' ? 'json' : 'sse'))
  const clientStatus = extra?.clientStatus ?? 200
  const deltas = extra?.delta ? [{ id: extra.delta.id, patch: extra.delta.patch }] : []
  const meta = {
    requestStream,
    upstreamKind,
    oracleFormat: oracle.format,
    clientFormat,
    clientStatus,
    expectedContentType: clientFormat === 'sse' ? 'text/event-stream' : 'application/json',
    sources: [
      'src/adapters/openai-chat-adapter.ts:101-144',
      'src/routes/chat-completions/strategy.ts:26-48',
      'src/lib/execution-strategy.ts:31-144',
      'src/lib/sse-adapter.ts:18-26',
    ],
    deltas,
  }

  fs.writeFileSync(path.join(outDir, `${name}.upstream.${upstreamKind}`), upstreamText)
  fs.writeFileSync(path.join(outDir, `${name}.oracle.${oracle.format}`), oracle.text)
  fs.writeFileSync(path.join(outDir, `${name}.client.${clientFormat}`), clientText)
  fs.writeFileSync(path.join(outDir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
}

console.log(`generated ${cases.length} response fixtures, failures=${failures}`)
process.exit(failures === 0 ? 0 : 1)
