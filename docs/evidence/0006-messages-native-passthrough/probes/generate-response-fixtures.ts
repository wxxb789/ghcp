import fs from 'node:fs'
import path from 'node:path'
import { events } from 'file:///Q:/repos/ghc-proxy/node_modules/fetch-event-stream/esm/mod.js'
import { createNativeMessagesStrategy } from 'file:///Q:/repos/ghc-proxy/src/routes/messages/strategies/native-messages.ts'
import { runStrategy } from 'file:///Q:/repos/ghc-proxy/src/lib/execution-strategy.ts'
import { sseAdapter } from 'file:///Q:/repos/ghc-proxy/src/lib/sse-adapter.ts'

const dir = 'Q:/repos/ghcp-wt/g0006/tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire/response'
fs.mkdirSync(dir, { recursive: true })

const sseCases = {
  'basic': 'event: message_start\ndata: {"type":"message_start"}\n\n',
  'id-retry-comment': ': ping\nid: 7\nretry: 50\ndata: {"a":1}\n\n',
  'dataless-retry': 'retry: 5\n\n',
  'dataless-retry-invalid': 'retry: abc\n\n',
  'dataless-retry-empty': 'retry:\n\n',
  'dataless-id': 'id: 9\n\n',
  'dataless-id-nul': 'id: a\u0000b\n\n',
  'dataless-event': 'event: ping\n\n',
  'emptyevent-dataless': 'event:\n\n',
  'emptyevent-data': 'event: \ndata: q\n\n',
  'no-space': 'data:{"a":1}\n\n',
  'two-space': 'data:  two\n\n',
  'tab': 'data:\tx\n\n',
  'nbsp': 'data:\u00A0x\n\n',
  'bom-space': 'data:\uFEFFx\n\n',
  'nel-kept': 'data:\u0085x\n\n',
  'zwsp-kept': 'data:\u200Bx\n\n',
  'trailing-spaces': 'data: [1, 2]  \n\n',
  'bare-data': 'data\n\ndata: END\n\n',
  'leading-space-field': ' data: x\ndata : y\ndata: ok\n\n',
  'crlf': 'event: a\r\ndata: one\r\n\r\n',
  'cr-only': 'event: a\rdata: two\r\r',
  'multiline': 'data: a\ndata: b\n\n',
  'multiline-empty-line': 'data: a\ndata:\ndata: b\n\n',
  'unterminated': 'data: tail',
  'trailing-unterminated': 'data: one\n\ndata: tail',
  'event-trailing-space': 'event: ping \ndata: x\n\n',
  'unicode-event': 'event: \u00A0h\u00e9llo\ndata: x\n\n',
  'empty-stream': '',
  'metadata-only': 'event: meta\ndata: {"x":1}\n\n',
}

const jsonCases = {
  'json-basic': '{"type":"message","id":"m","content":[]}',
  'json-array': '[1, 2]',
  'json-no-type': '{"id":"x"}',
  'json-number-format': '{"n":1.0, "a": 2}',
}

const payload = {
  model: 'claude-opus-5.5',
  max_tokens: 16,
  messages: [{ role: 'user', content: 'hi' }],
}

async function runStreamOracle(upstreamText) {
  const controller = new AbortController()
  const copilotClient = {
    async createMessages() {
      const response = new Response(upstreamText, {
        status: 200,
        headers: { 'content-type': 'text/event-stream' },
      })
      return events(response)
    },
  }
  const strategy = createNativeMessagesStrategy(copilotClient, { ...payload, stream: true }, undefined, {
    signal: controller.signal,
    requestContext: {},
  })
  const result = await runStrategy(strategy, { signal: controller.signal, cleanup: () => {} })
  if (result.kind !== 'stream') throw new Error('expected a stream result')
  const outputs = []
  const frames = []
  for await (const item of sseAdapter(result.generator)) {
    frames.push(item.toSSE())
    outputs.push({ event: item.event, data: item.data })
  }
  return { oracleText: frames.join(''), outputs }
}

async function runJsonOracle(upstreamText) {
  const controller = new AbortController()
  const copilotClient = {
    async createMessages() {
      const response = new Response(upstreamText, {
        status: 200,
        headers: { 'content-type': 'application/json' },
      })
      return await response.json()
    },
  }
  const strategy = createNativeMessagesStrategy(copilotClient, { ...payload, stream: false }, undefined, {
    signal: controller.signal,
    requestContext: {},
  })
  const result = await runStrategy(strategy, { signal: controller.signal, cleanup: () => {} })
  if (result.kind !== 'json') throw new Error('expected a json result')
  return JSON.stringify(result.data)
}

// ghcp writes one data: line per original line (delta messages-sse-multiline).
function clientTextFor(outputs) {
  let text = ''
  for (const output of outputs) {
    if (output.event) text += `event: ${output.event}\n`
    for (const line of String(output.data ?? '').split('\n')) {
      text += `data: ${line}\n`
    }
    text += '\n'
  }
  return text
}

for (const [name, upstream] of Object.entries(sseCases)) {
  const { oracleText, outputs } = await runStreamOracle(upstream)
  const clientText = clientTextFor(outputs)
  const patches = []
  for (let index = 0; index < outputs.length; index++) {
    if (String(outputs[index].data ?? '').includes('\n')) {
      patches.push({ op: 'replace', path: `/${index}/data`, value: outputs[index].data })
    }
  }
  const meta = {
    requestStream: true,
    upstreamKind: 'sse',
    clientStatus: 200,
    expectedContentType: 'text/event-stream',
    sources: ['src/routes/messages/strategies/native-messages.ts:129-134', 'src/lib/sse-adapter.ts:18-26'],
    deltas: patches.length > 0 ? [{ id: 'messages-sse-multiline', patch: patches }] : [],
  }
  fs.writeFileSync(path.join(dir, `${name}.upstream.sse`), upstream)
  fs.writeFileSync(path.join(dir, `${name}.oracle.sse`), oracleText)
  fs.writeFileSync(path.join(dir, `${name}.client.sse`), clientText)
  fs.writeFileSync(path.join(dir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
}

for (const [name, upstream] of Object.entries(jsonCases)) {
  const oracleText = await runJsonOracle(upstream)
  const canonicalEqual = JSON.stringify(JSON.parse(oracleText)) === JSON.stringify(JSON.parse(upstream))
  const deltas = oracleText === upstream
    ? []
    : canonicalEqual
      ? [{ id: 'messages-response-bytes', patch: [] }]
      : null
  if (deltas === null) throw new Error(`json response oracle differs structurally: ${name}`)
  const meta = {
    requestStream: false,
    upstreamKind: 'json',
    clientStatus: 200,
    expectedContentType: 'application/json',
    sources: ['src/routes/messages/strategies/native-messages.ts:114-125', 'src/lib/execution-strategy.ts:31-144'],
    deltas,
  }
  fs.writeFileSync(path.join(dir, `${name}.upstream.json`), upstream)
  fs.writeFileSync(path.join(dir, `${name}.oracle.json`), oracleText)
  fs.writeFileSync(path.join(dir, `${name}.client.json`), upstream)
  fs.writeFileSync(path.join(dir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
}

console.log('wrote', Object.keys(sseCases).length + Object.keys(jsonCases).length)
