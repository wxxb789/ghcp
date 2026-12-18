import fs from 'node:fs'
import path from 'node:path'

const dir = 'Q:/repos/ghcp-wt/g0006/tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire/response'
fs.mkdirSync(dir, { recursive: true })

const sseCases = {
  'basic': { upstream: 'event: message_start\ndata: {"type":"message_start"}\n\n', client: 'event: message_start\ndata: {"type":"message_start"}\n\n' },
  'id-retry-comment': { upstream: ': ping\nid: 7\nretry: 50\ndata: {"a":1}\n\n', client: 'data: {"a":1}\n\n' },
  'dataless-retry': { upstream: 'retry: 5\n\n', client: 'data: \n\n' },
  'dataless-id': { upstream: 'id: 9\n\n', client: 'data: \n\n' },
  'dataless-event': { upstream: 'event: ping\n\n', client: 'event: ping\ndata: \n\n' },
  'emptyevent-dataless': { upstream: 'event:\n\n', client: 'data: \n\n' },
  'emptyevent-data': { upstream: 'event: \ndata: q\n\n', client: 'data: q\n\n' },
  'no-space': { upstream: 'data:{"a":1}\n\n', client: 'data: {"a":1}\n\n' },
  'two-space': { upstream: 'data:  two\n\n', client: 'data: two\n\n' },
  'tab': { upstream: 'data:\tx\n\n', client: 'data: x\n\n' },
  'nbsp': { upstream: 'data:\u00A0x\n\n', client: 'data: x\n\n' },
  'bom-space': { upstream: 'data:\uFEFFx\n\n', client: 'data: x\n\n' },
  'nel-kept': { upstream: 'data:\u0085x\n\n', client: 'data: \u0085x\n\n' },
  'zwsp-kept': { upstream: 'data:\u200Bx\n\n', client: 'data: \u200Bx\n\n' },
  'trailing-spaces': { upstream: 'data: [1, 2]  \n\n', client: 'data: [1, 2]  \n\n' },
  'bare-data': { upstream: 'data\n\ndata: END\n\n', client: 'data: END\n\n' },
  'leading-space-field': { upstream: ' data: x\ndata : y\ndata: ok\n\n', client: 'data: ok\n\n' },
  'crlf': { upstream: 'event: a\r\ndata: one\r\n\r\n', client: 'event: a\ndata: one\n\n' },
  'cr-only': { upstream: 'event: a\rdata: two\r\r', client: 'event: a\ndata: two\n\n' },
  'multiline': { upstream: 'data: a\ndata: b\n\n', client: 'data: a\ndata: b\n\n', oracle: 'data: a\nb\n\n', deltaValue: 'a\nb' },
  'multiline-empty-line': { upstream: 'data: a\ndata:\ndata: b\n\n', client: 'data: a\ndata: \ndata: b\n\n', oracle: 'data: a\n\nb\n\n', deltaValue: 'a\n\nb' },
  'unterminated': { upstream: 'data: tail', client: '' },
  'trailing-unterminated': { upstream: 'data: one\n\ndata: tail', client: 'data: one\n\n' },
  'event-trailing-space': { upstream: 'event: ping \ndata: x\n\n', client: 'event: ping \ndata: x\n\n' },
  'unicode-event': { upstream: 'event: \u00A0h\u00e9llo\ndata: x\n\n', client: 'event: h\u00e9llo\ndata: x\n\n' },
  'empty-stream': { upstream: '', client: '' },
  'metadata-only': { upstream: 'event: meta\ndata: {"x":1}\n\n', client: 'event: meta\ndata: {"x":1}\n\n' },
}

for (const [name, spec] of Object.entries(sseCases)) {
  fs.writeFileSync(path.join(dir, `${name}.upstream.sse`), spec.upstream)
  fs.writeFileSync(path.join(dir, `${name}.oracle.sse`), spec.oracle ?? spec.client)
  fs.writeFileSync(path.join(dir, `${name}.client.sse`), spec.client)
  const meta = {
    requestStream: true,
    upstreamKind: 'sse',
    clientStatus: 200,
    expectedContentType: 'text/event-stream',
    sources: ['src/routes/messages/strategies/native-messages.ts:129-134', 'src/lib/sse-adapter.ts:18-26'],
    deltas: spec.deltaValue !== undefined
      ? [{ id: 'messages-sse-multiline', patch: [{ op: 'replace', path: '/0/data', value: spec.deltaValue }] }]
      : [],
  }
  fs.writeFileSync(path.join(dir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
}

const jsonCases = {
  'json-basic': '{"type":"message","id":"m","content":[]}',
  'json-array': '[1, 2]',
  'json-no-type': '{"id":"x"}',
  'json-number-format': '{"n":1.0, "a": 2}',
}
for (const [name, body] of Object.entries(jsonCases)) {
  fs.writeFileSync(path.join(dir, `${name}.upstream.json`), body)
  fs.writeFileSync(path.join(dir, `${name}.oracle.json`), body)
  fs.writeFileSync(path.join(dir, `${name}.client.json`), body)
  const meta = {
    requestStream: false,
    upstreamKind: 'json',
    clientStatus: 200,
    expectedContentType: 'application/json',
    sources: ['src/routes/messages/strategies/native-messages.ts:114-125', 'src/lib/execution-strategy.ts:31-144'],
    deltas: [],
  }
  fs.writeFileSync(path.join(dir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
}
console.log('wrote', Object.keys(sseCases).length + Object.keys(jsonCases).length)
