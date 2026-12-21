import crypto from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { configureUpstreamRequestQueue } from 'ghc-proxy/src/clients/factory.ts'
import { createServer } from 'ghc-proxy/src/server.ts'
import { authStore, configStore, modelCache, runtimeStore } from 'ghc-proxy/src/state/index.ts'

const root = process.env.GHCP_REPO_ROOT || process.cwd()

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
    supported_endpoints: ['/responses'],
    capabilities: { supports: { tool_calls: true }, limits: { max_output_tokens: 32000 } },
  },
  {
    id: 'grok-4.5',
    vendor: 'xAI',
    name: 'Grok 4.5',
    supported_endpoints: ['/responses'],
    capabilities: { supports: { reasoning_effort: ['low', 'medium', 'high'] }, limits: {} },
  },
]

const marker = '__SUBAGENT_MARKER__{"agent_id":"bench-agent","session_id":"bench-session","agent_type":"task"}'
const targetBytes = 20 * 1024

function buildRequest() {
  const functions = []
  for (let i = 0; i < 8; i++) {
    functions.push({
      type: 'function',
      name: `function_${i}`,
      description: `Benchmark function tool ${i} with geometric schema annotations.`,
      parameters: {
        type: 'object',
        title: `Tool ${i}`,
        $schema: 'http://json-schema.org/draft-07/schema#',
        properties: {
          query: { type: 'string', description: 'search query', title: 'Query', default: '' },
          limit: { type: 'integer', minimum: 1, maximum: 50, example: 5 },
          path: { type: 'string', format: 'uri-reference', deprecated: false },
        },
        required: ['query'],
        additionalProperties: false,
      },
      strict: null,
    })
  }

  const input = [
    { type: 'item_reference', id: 'ref_drop' },
    { type: 'function_call_output', call_id: 'orphan_call', output: 'orphan output' },
    { type: 'function_call', call_id: 'call_keep', name: 'function_0', arguments: '{"query":"status"}' },
    { type: 'function_call_output', call_id: 'call_keep', output: 'status ok' },
    { type: 'message', role: 'assistant', content: 'acknowledged', phase: 'commentary' },
    { type: 'message', role: 'user', content: [{ type: 'input_text', text: 'PAD' + marker }] },
  ]

  return {
    model: 'gpt-4.1',
    stream: true,
    store: true,
    max_output_tokens: 10,
    instructions: 'You are a coding agent working in a local repository.',
    tools: [
      ...functions,
      {
        type: 'custom',
        name: 'apply_patch',
        description: 'Apply a patch to the workspace',
        format: { type: 'grammar', syntax: 'lark', definition: 'start: /.+/' },
      },
      { type: 'web_search', search_context_size: 'medium' },
    ],
    input,
  }
}

function fitRequest(request) {
  const part = request.input[request.input.length - 1].content[0]
  const base = buildRequest()
  base.input[base.input.length - 1].content[0].text = 'PAD' + marker
  const baseBytes = Buffer.byteLength(JSON.stringify(base), 'utf8')
  const delta = targetBytes - baseBytes
  if (delta < 0) throw new Error(`base request ${baseBytes} exceeds ${targetBytes}`)
  part.text = 'x'.repeat(delta) + 'PAD' + marker
  const json = JSON.stringify(request)
  const actual = Buffer.byteLength(json, 'utf8')
  if (actual !== targetBytes) throw new Error(`request length ${actual} != ${targetBytes}`)
  return json
}

function line(event, data) {
  return `event: ${event}\ndata: ${JSON.stringify(data)}\n\n`
}

const responseSse =
  line('response.created', {
    type: 'response.created',
    sequence_number: 0,
    response: { id: 'resp_s7_a', object: 'response', status: 'in_progress' },
  })
  + line('response.output_item.added', {
    type: 'response.output_item.added',
    sequence_number: 1,
    output_index: 0,
    item: { id: 'item_s7_a', type: 'message', role: 'assistant', content: [] },
  })
  + line('response.output_text.delta', {
    type: 'response.output_text.delta',
    sequence_number: 2,
    output_index: 0,
    item_id: 'item_s7_b',
    content_index: 0,
    delta: 'Deterministic streamed answer for scenario S7.',
  })
  + line('response.output_text.done', {
    type: 'response.output_text.done',
    sequence_number: 3,
    output_index: 0,
    item_id: 'item_s7_c',
    content_index: 0,
    text: 'Deterministic streamed answer for scenario S7.',
  })
  + line('response.output_item.done', {
    type: 'response.output_item.done',
    sequence_number: 4,
    output_index: 0,
    item: {
      id: 'item_s7_b',
      type: 'message',
      role: 'assistant',
      content: [{ type: 'output_text', text: 'Deterministic streamed answer for scenario S7.' }],
    },
  })
  + line('response.completed', {
    type: 'response.completed',
    sequence_number: 5,
    response: { id: 'resp_s7_b', object: 'response', status: 'completed', output: [] },
  })

const requestJson = fitRequest(buildRequest())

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
modelCache.cacheModels({ data: structuredClone(catalog) })
runtimeStore.requests.reset()

let captured = null
let capturedEffects = null
globalThis.fetch = async (input, init) => {
  const request = new Request(input, init)
  const snapshot = runtimeStore.requests.snapshot()
  capturedEffects = snapshot.active[0]?.effects ?? snapshot.recent[0]?.effects ?? []
  captured = {
    method: request.method,
    url: request.url,
    headers: Object.fromEntries(request.headers),
    body: await request.text(),
  }
  return new Response(responseSse, {
    status: 200,
    headers: { 'content-type': 'text/event-stream' },
  })
}

const app = createServer({ logRequests: false })
let response
let clientSse
try {
  response = await app.handle(new Request('http://localhost/responses', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: requestJson,
  }))
  clientSse = await response.text()
} finally {
  configStore.isFunctionApplyPatchEnabled = () => true
  globalThis.fetch = undefined
}

if (!captured) throw new Error('no upstream request captured for S7')
if (response.status !== 200) throw new Error(`S7 status ${response.status}`)

function extractPlanHeaders(headers) {
  const map = {
    'x-initiator': 'X-Initiator',
    'x-interaction-type': 'X-Interaction-Type',
    'x-agent-task-id': 'X-Agent-Task-Id',
    'x-parent-agent-id': 'X-Parent-Agent-Id',
    'x-client-session-id': 'X-Client-Session-Id',
    'x-interaction-id': 'X-Interaction-Id',
    'x-client-machine-id': 'X-Client-Machine-Id',
    'copilot-vision-request': 'copilot-vision-request',
  }
  const result = {}
  for (const [key, value] of Object.entries(headers)) {
    const mapped = map[key.toLowerCase()]
    if (mapped) result[mapped] = value
  }
  return result
}

function effectListFromSnapshot(effects) {
  const result = []
  for (const { id, count } of effects || []) {
    if (id === 'responses.input_items_filtered' || id === 'responses.phase_filtered' || id === 'responses.parameter_filter' || id === 'responses.function_apply_patch' || id === 'responses.function_schema_normalized') {
      result.push(`${id}:${count}`)
    } else if (id.startsWith('responses.')) {
      result.push(id)
    }
  }
  return [...new Set(result)]
}

const oracle = captured.body
const meta = {
  inboundHeaders: {},
  catalog,
  applyPatch: true,
  expectedHeaders: extractPlanHeaders(captured.headers),
  expectedEffects: effectListFromSnapshot(capturedEffects),
  oracleStatus: 200,
  sources: [
    'src/routes/responses/handler.ts:57-125,172-361',
    'src/transform/responses-upstream.ts:33-88',
    'src/transform/responses-input.ts:25-47',
    'src/transform/parameter-filter.ts:16-32,192-222',
    'src/core/capi/subagent-marker.ts:252-343',
    'src/transform/context-management.ts:23-36,112-131',
  ],
  deltas: [],
}

emit('bench/scenarios/s7/request.json', requestJson + '\n')
emit('bench/scenarios/s7/response.sse', responseSse)
emit('bench/scenarios/s7/response.client.sse', clientSse)
emit('bench/scenarios/s7/upstream.responses.json', oracle)
emit('bench/scenarios/s7/upstream.responses.oracle.json', oracle)
emit('bench/scenarios/s7/upstream.responses.meta.json', JSON.stringify(meta, null, 2) + '\n')

const scenariosPath = path.join(root, 'bench', 'scenarios', 'scenarios.json')
const scenarios = JSON.parse(fs.readFileSync(scenariosPath, 'utf8'))
const existing = scenarios.scenarios.filter((entry) => entry.id !== 'S7')
existing.push({
  id: 'S7',
  title: 'responses passthrough stream, 20 KB request',
  client_protocol: 'openai-responses',
  upstream_wire: 'copilot-responses',
  mode: 'stream',
  request: 's7/request.json',
  response: 's7/response.sse',
  stage: 'pre-parity',
})
scenarios.scenarios = existing
fs.writeFileSync(scenariosPath, JSON.stringify(scenarios, null, 2) + '\n')
console.log('scenarios updated')
