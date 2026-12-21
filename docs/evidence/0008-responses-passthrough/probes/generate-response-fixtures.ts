import crypto from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { events } from 'ghc-proxy/node_modules/fetch-event-stream/esm/mod.js'
import { configureUpstreamRequestQueue } from 'ghc-proxy/src/clients/factory.ts'
import { createServer } from 'ghc-proxy/src/server.ts'
import { authStore, modelCache, runtimeStore } from 'ghc-proxy/src/state/index.ts'

const root = process.env.GHCP_REPO_ROOT || process.cwd()
const dir = path.join(root, 'tests', 'Ghcp.CodecTests', 'Fixtures', 'CopilotResponsesWire', 'response')
fs.mkdirSync(dir, { recursive: true })

function emit(relPath, content) {
  const target = path.join(root, relPath)
  fs.mkdirSync(path.dirname(target), { recursive: true })
  const bytes = Buffer.from(content)
  fs.writeFileSync(target, bytes)
  console.log(`wrote ${relPath.replaceAll('\\', '/')} sha256=${crypto.createHash('sha256').update(bytes).digest('hex')}`)
}

const catalog = [
  {
    id: 'gpt-4.1',
    vendor: 'OpenAI',
    name: 'GPT-4.1',
    supported_endpoints: ['/chat/completions', '/responses'],
    capabilities: { supports: {}, limits: { max_output_tokens: 32000 } },
  },
]

authStore.copilotToken = 'fixture-copilot-token'
authStore.copilotTokenExpiresAt = Date.now() + 60 * 60 * 1000
authStore.copilotTokenLastRefreshAt = Date.now()
authStore.copilotTokenLastRefreshSucceeded = true
authStore.accountType = 'individual'
authStore.manualApprove = false
authStore.rateLimitSeconds = undefined
authStore.rateLimitWait = false
authStore.upstream = 'github'
configureUpstreamRequestQueue({ maxRetries: 0 })

const jsonUpstream = (body, status = 200, contentType = 'application/json') => ({
  status,
  contentType,
  body,
  kind: 'json',
})
const sseUpstream = (body, status = 200) => ({
  status,
  contentType: 'text/event-stream',
  body,
  kind: 'sse',
})

const cases = {}
const add = (name, upstream, requestStream, options = {}) => {
  cases[name] = { upstream, requestStream, ...options }
}

const line = (event, data, id) => {
  let text = ''
  if (id !== undefined) text += `id: ${id}\n`
  if (event !== undefined) text += `event: ${event}\n`
  text += `data: ${data}\n\n`
  return text
}

// Stream framing cases.
add('framing-basic', sseUpstream(line('response.created', '{"type":"response.created","response":{"id":"resp_A"}}')), true)
add('framing-id', sseUpstream(line('message', '{"a":1}', '7')), true)
add('framing-id-empty', sseUpstream(line('message', '{"a":1}', '')), true)
add('framing-id-bare', sseUpstream('id\ndata: {"a":1}\n\n'), true)
add('framing-id-zero', sseUpstream(line('message', '{"a":1}', '0')), true)
add('framing-id-nul', sseUpstream(line('message', '{"a":1}', 'a\u0000b')), true)
add('framing-no-carry-over', sseUpstream(
  line('message', '{"a":1}', '1') + line('message', '{"a":2}'),
), true)
add('framing-retry-comment', sseUpstream(': ping\nid: 7\nretry: 50\ndata: {"a":1}\n\n'), true)
add('framing-multiline', sseUpstream('data: {"a":\ndata: 1}\n\n'), true)
add('framing-done', sseUpstream('data: [DONE]\n\n'), true)
add('framing-nonjson', sseUpstream('data: plain text\n\n'), true)
add('framing-number', sseUpstream('data: 42\n\n'), true)
add('framing-unterminated', sseUpstream('data: tail'), true)
add('framing-crlf', sseUpstream('event: a\r\ndata: {"x":1}\r\n\r\n'), true)
add('framing-cr-only', sseUpstream('event: a\rdata: two\r\r'), true)
add('framing-dataless-event', sseUpstream('event: ping\n\n'), true)
add('framing-empty-event', sseUpstream('event:\ndata: {"a":1}\n\n'), true)
add('framing-two-space', sseUpstream('data:  two\n\n'), true)
add('framing-space-id-tab', sseUpstream('id:\t9\nevent: x\ndata: {"a":1}\n\n'), true)

// Stream identity cases.
add('identity-response-drift', sseUpstream(
  line('response.created', '{"type":"response.created","response":{"id":"resp_A","status":"in_progress"}}')
  + line('response.in_progress', '{"type":"response.in_progress","response":{"id":"resp_B","status":"in_progress"}}')
  + line('response.completed', '{"type":"response.completed","response":{"id":"resp_C","status":"completed"}}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-item-added-drift', sseUpstream(
  line('response.output_item.added', '{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A","type":"message"}}')
  + line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":0,"item_id":"item_B","delta":"x"}')
  + line('response.output_item.done', '{"type":"response.output_item.done","output_index":0,"item":{"id":"item_C","type":"message"}}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-presseed-delta-untouched', sseUpstream(
  line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":0,"item_id":"item_B","delta":"x"}')
  + line('response.output_item.added', '{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A","type":"message"}}')
  + line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":0,"item_id":"item_B","delta":"y"}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-no-event-does-not-seed', sseUpstream(
  'data: {"type":"response.output_item.added","output_index":0,"item":{"id":"item_A","type":"message"}}\n\n'
  + line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":0,"item_id":"item_B","delta":"x"}')
  + line('response.output_item.added', '{"type":"response.output_item.added","output_index":1,"item":{"id":"item_C","type":"message"}}')
  + line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":1,"item_id":"item_B","delta":"y"}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-done-seed-drift', sseUpstream(
  line('response.output_item.done', '{"type":"response.output_item.done","output_index":2,"item":{"id":"item_X","type":"message"}}')
  + line('response.output_item.done', '{"type":"response.output_item.done","output_index":2,"item":{"id":"item_Y","type":"message"}}')
  + line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":2,"item_id":"item_Y","delta":"z"}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-readded-item', sseUpstream(
  line('response.output_item.added', '{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A","type":"message"}}')
  + line('response.output_item.done', '{"type":"response.output_item.done","output_index":0,"item":{"id":"item_A","type":"message"}}')
  + line('response.output_item.added', '{"type":"response.output_item.added","output_index":0,"item":{"id":"item_B","type":"message"}}')
  + line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":0,"item_id":"item_B","delta":"x"}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-seed-and-item-id-same-frame', sseUpstream(
  line('response.output_item.added', '{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A","type":"message"},"item_id":"item_B"}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-empty-seed', sseUpstream(
  line('response.output_item.added', '{"type":"response.output_item.added","output_index":0,"item":{"id":"","type":"message"}}')
  + line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":0,"item_id":"item_B","delta":"x"}')
  + line('response.output_item.added', '{"type":"response.output_item.added","output_index":0,"item":{"id":"item_A","type":"message"}}')
  + line('response.output_text.delta', '{"type":"response.output_text.delta","output_index":0,"item_id":"item_B","delta":"y"}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-sequence-number', sseUpstream(
  line('response.output_item.added', '{"type":"response.output_item.added","sequence_number":1,"output_index":0,"item":{"id":"item_A","type":"message"}}')
  + line('response.output_text.delta', '{"type":"response.output_text.delta","sequence_number":42,"output_index":0,"item_id":"item_B","delta":"x"}'),
), true, { deltaIds: ['responses-response-bytes'], canonicalEventsOnly: true })
add('identity-unmutated-raw-bytes', sseUpstream(
  line('response.created', '{"type":"response.created","response":{"id":"resp_A"}}')
  + line('response.in_progress', '{ "type" : "response.in_progress", "response" : { "id" : "resp_A" } }'),
), true, { canonicalEventsOnly: true })

// Terminal observation cases.
add('terminal-completed', sseUpstream(
  line('response.created', '{"type":"response.created","response":{"id":"resp_A","status":"in_progress"}}')
  + line('response.completed', '{"type":"response.completed","response":{"id":"resp_A","status":"completed"}}'),
), true, { expectedTerminal: 'none' })
add('terminal-incomplete', sseUpstream(
  line('response.incomplete', '{"type":"response.incomplete","response":{"id":"resp_A","status":"incomplete"}}'),
), true, { expectedTerminal: 'none' })
add('terminal-failed-status', sseUpstream(
  line('response.failed', '{"type":"response.failed","response":{"id":"resp_A","status":"failed"}}'),
), true, { expectedTerminal: 'response_failed' })
add('terminal-completed-with-error', sseUpstream(
  line('response.completed', '{"type":"response.completed","response":{"id":"resp_A","status":"completed","error":{"message":"boom"}}}'),
), true, { expectedTerminal: 'response_failed' })
add('terminal-failed-event-no-error', sseUpstream(
  line('response.failed', '{"type":"response.failed","response":{"id":"resp_A","status":"in_progress"}}'),
), true, { expectedTerminal: 'none' })
add('stream-eof-no-terminal', sseUpstream(
  line('response.created', '{"type":"response.created","response":{"id":"resp_A","status":"in_progress"}}'),
), true, { expectedTerminal: 'response_stream_eof' })

// Non-stream cases.
add('nonstream-json', jsonUpstream('{"id":"resp_1","object":"response","status":"completed","output":[]}'), false)
add('nonstream-json-whitespace', jsonUpstream('{ "id" : "resp_1", "status" : "completed", "output" : [] }'), false)
add('nonstream-201', jsonUpstream('{"id":"resp_1","status":"completed","output":[]}', 201), false)
add('nonstream-failed-status', jsonUpstream('{"id":"resp_1","status":"failed","output":[]}'), false, { expectedTerminal: 'response_failed' })
add('nonstream-error-truthy', jsonUpstream('{"id":"resp_1","error":{"message":"boom"}}'), false, { expectedTerminal: 'response_failed' })
add('nonstream-nonjson', jsonUpstream('<html>not json</html>', 200, 'text/plain'), false, { errorShape: true })
add('nonstream-sse-body', sseUpstream('event: response.created\ndata: {}\n\n'), false, { errorShape: true })
add('stream-json-body', jsonUpstream('{"id":"resp_1","status":"completed","output":[]}'), true, { streamJsonMode: true })

function splitOracleMultiline(text) {
  if (!text.includes('\n\n')) return text
  const blocks = text.split('\n\n')
  const output = []
  for (let blockIndex = 0; blockIndex < blocks.length; blockIndex++) {
    const block = blocks[blockIndex]
    if (block.length === 0) continue
    const lines = block.split('\n')
    const dataIndex = lines.findIndex(line => line.startsWith('data: '))
    if (dataIndex < 0) {
      output.push(block)
      continue
    }
    const payload = [lines[dataIndex].slice('data: '.length), ...lines.slice(dataIndex + 1)].join('\n')
    const prefix = lines.slice(0, dataIndex)
    output.push([...prefix, ...payload.split('\n').map(part => `data: ${part}`)].join('\n'))
  }
  return output.join('\n\n') + (text.endsWith('\n\n') ? '\n\n' : '')
}

function terminalName(errorSummary) {
  if (errorSummary === 'Upstream HTTP 200 (response_failed)') return 'response_failed'
  if (errorSummary === 'Upstream HTTP 200 (response_stream_eof)') return 'response_stream_eof'
  return 'none'
}

async function runCase(name, spec) {
  runtimeStore.requests.reset()
  modelCache.cacheModels({ data: structuredClone(catalog) })
  const payload = {
    model: 'gpt-4.1',
    input: [{ role: 'user', content: 'hi' }],
    stream: spec.requestStream,
  }
  globalThis.fetch = async () => new Response(spec.upstream.body, {
    status: spec.upstream.status,
    headers: { 'content-type': spec.upstream.contentType },
  })
  const app = createServer({ logRequests: false })
  let response
  let oracleText
  try {
    response = await app.handle(new Request('http://localhost/responses', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify(payload),
    }))
    oracleText = await response.text()
  } finally {
    globalThis.fetch = undefined
  }
  const snapshot = runtimeStore.requests.snapshot()
  const errorSummary = snapshot.recent[0]?.errorSummary ?? snapshot.active[0]?.errorSummary
  const observedTerminal = terminalName(errorSummary)
  const oracleContentType = response.headers.get('content-type')
  const clientStatus = spec.errorShape ? 500 : 200
  let expectedContentType = oracleContentType ? oracleContentType.split(';')[0].trim() : null
  if (spec.streamJsonMode) expectedContentType = null
  if (spec.errorShape) expectedContentType = 'application/json'
  if (spec.requestStream && !spec.streamJsonMode && !spec.errorShape) expectedContentType = 'text/event-stream'
  if (!spec.requestStream && !spec.errorShape) expectedContentType = 'application/json'

  const deltas = []
  let clientText = oracleText
  if (spec.errorShape) {
    let parsed = JSON.parse(oracleText)
    if (parsed.error && typeof parsed.error === 'object') {
      parsed = { ...parsed, error: { ...parsed.error, message: '' } }
    }
    clientText = JSON.stringify(parsed)
    deltas.push({ id: 'runtime-error-message', patch: [] })
  } else if (!spec.requestStream) {
    clientText = spec.upstream.body
    if (clientText !== oracleText) {
      if (JSON.stringify(JSON.parse(oracleText)) !== JSON.stringify(JSON.parse(clientText))) {
        throw new Error(`${name}: non-stream oracle differs structurally`)
      }
      deltas.push({ id: 'responses-response-bytes', patch: [] })
    }
  } else {
    clientText = splitOracleMultiline(oracleText)
    if (clientText !== oracleText) {
      const patches = []
      let index = 0
      for await (const chunk of events(new Response(clientText, { headers: { 'content-type': 'text/event-stream' } }))) {
        if (typeof chunk.data === 'string' && chunk.data.includes('\n')) {
          let value = chunk.data
          try {
            value = JSON.parse(chunk.data)
          } catch {
          }
          patches.push({ op: 'replace', path: `/${index}/data`, value })
        }
        index++
      }
      deltas.push({ id: 'responses-sse-multiline', patch: patches })
    }
    for (const id of spec.deltaIds || []) {
      if (!deltas.some(delta => delta.id === id)) {
        deltas.push({ id, patch: [] })
      }
    }
  }

  const upstreamExt = spec.upstream.kind
  const oracleExt = spec.requestStream ? 'sse' : 'json'
  const meta = {
    requestStream: spec.requestStream,
    upstreamKind: spec.upstream.kind,
    upstreamStatus: spec.upstream.status,
    upstreamContentType: spec.upstream.contentType,
    oracleKind: oracleExt,
    clientKind: oracleExt,
    clientStatus,
    expectedContentType,
    expectedTerminal: spec.expectedTerminal ?? observedTerminal,
    observedTerminal,
    oracleContentType,
    canonicalEventsOnly: Boolean(spec.canonicalEventsOnly),
    sources: [
      'src/routes/responses/strategy.ts:20-114',
      'src/routes/responses/handler.ts:137-163',
      'src/lib/execution-strategy.ts:84-144',
      'src/lib/sse-adapter.ts',
      'node_modules/elysia/dist/utils.mjs:538-556',
    ],
    deltas,
  }
  const rel = path.join('tests', 'Ghcp.CodecTests', 'Fixtures', 'CopilotResponsesWire', 'response')
  emit(path.join(rel, `${name}.upstream.${upstreamExt}`), spec.upstream.body)
  emit(path.join(rel, `${name}.oracle.${oracleExt}`), oracleText)
  emit(path.join(rel, `${name}.client.${oracleExt}`), clientText)
  emit(path.join(rel, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
}

for (const [name, spec] of Object.entries(cases)) {
  await runCase(name, spec)
}
