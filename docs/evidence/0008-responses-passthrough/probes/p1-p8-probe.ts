import crypto from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { configureUpstreamRequestQueue } from 'ghc-proxy/src/clients/factory.ts'
import { createServer } from 'ghc-proxy/src/server.ts'
import { authStore, configStore, modelCache, runtimeStore } from 'ghc-proxy/src/state/index.ts'

const root = process.env.GHCP_REPO_ROOT || process.cwd()
const lines = []
const log = (line) => { lines.push(line); console.log(line) }

const catalog = [
  { id: 'gpt-4.1', vendor: 'OpenAI', name: 'GPT-4.1', supported_endpoints: ['/chat/completions', '/responses'], capabilities: { supports: { tool_calls: true }, limits: { max_output_tokens: 32000 } } },
  { id: 'grok-4.5', vendor: 'xAI', name: 'Grok 4.5', supported_endpoints: ['/responses'], capabilities: { supports: { reasoning_effort: ['low', 'medium', 'high'] }, limits: {} } },
  { id: 'chat-only', vendor: 'Synthetic', name: 'Chat Only', supported_endpoints: ['/chat/completions'], capabilities: { supports: {}, limits: {} } },
  { id: 'messages-only', vendor: 'Synthetic', name: 'Messages Only', supported_endpoints: ['/v1/messages'], capabilities: { supports: {}, limits: {} } },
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

const marker = '__SUBAGENT_MARKER__{"agent_id":"agent-1","session_id":"sess-1"}'

async function call(method, requestPath, body, headers = {}, upstream = { status: 200, body: '{"id":"resp_probe","object":"response","status":"completed","output":[]}', contentType: 'application/json' }) {
  runtimeStore.requests.reset()
  modelCache.cacheModels({ data: structuredClone(catalog) })
  let captured = null
  globalThis.fetch = async (input, init) => {
    const request = new Request(input, init)
    captured = {
      method: request.method,
      url: request.url.replace(/^https?:\/\/[^/]+/, ''),
      headers: Object.fromEntries(request.headers),
      body: request.method === 'POST' ? await request.text() : null,
    }
    const responseHeaders = upstream.contentType ? { 'content-type': upstream.contentType } : {}
    return new Response(upstream.body ?? '', { status: upstream.status ?? 200, headers: responseHeaders })
  }
  try {
    const app = createServer({ logRequests: false })
    const init = {
      method,
      headers: { ...(body === undefined ? {} : { 'content-type': 'application/json' }), ...headers },
      body: body === undefined ? undefined : (typeof body === 'string' ? body : JSON.stringify(body)),
    }
    const response = await app.handle(new Request(`http://localhost${requestPath}`, init))
    const text = await response.text()
    return { status: response.status, body: text, captured }
  } finally {
    globalThis.fetch = undefined
  }
}

const basic = () => ({ model: 'gpt-4.1', input: 'hi' })
const text = (result) => {
  try { return JSON.stringify(JSON.parse(result.body)) } catch { return result.body }
}

// p1: route matrix.
{
  const routes = [
    ['POST', '/responses'], ['POST', '/v1/responses'], ['POST', '/responses/'], ['POST', '/v1/responses/'],
    ['POST', '/responses/input_tokens'], ['POST', '/v1/responses/input_tokens/'],
    ['GET', '/responses/resp_x'], ['GET', '/v1/responses/resp_x/'],
    ['GET', '/responses/resp_x/input_items'], ['DELETE', '/v1/responses/resp_x/'],
    ['GET', '/V1/Responses'], ['GET', '/v1/responses//'], ['GET', '/api/v1/responses'],
    ['GET', '/v1/responses'], ['PUT', '/v1/responses'], ['POST', '/v1/responses/resp_x'],
    ['POST', '/v1/responses/resp_x/cancel'], ['POST', '/v1/responses/compact'],
  ]
  for (const [method, route] of routes) {
    const body = ['POST', 'PUT'].includes(method) ? basic() : undefined
    const result = await call(method, route, body)
    log(`p1 ${method} ${route} ${result.status}`)
  }
}

// p2: body parsing and Content-Type.
{
  for (const [label, body, headers] of [
    ['malformed', '{bad', {}],
    ['empty', '', {}],
    ['missing-ct', basic(), { 'content-type': '' }],
    ['text-ct', basic(), { 'content-type': 'text/plain' }],
    ['upper-ct', basic(), { 'content-type': 'Application/JSON' }],
    ['charset-ct', basic(), { 'content-type': 'application/json; charset=utf-8' }],
    ['duplicate', '{"model":"gpt-4.1","model":"gpt-4.1","input":"hi"}', {}],
  ]) {
    const result = await call('POST', '/responses', body, headers)
    log(`p2 ${label} ${result.status} ${text(result).slice(0, 120)}`)
  }
  for (const [label, payload] of [
    ['top-k', { ...basic(), top_k: null }],
    ['previous+conversation', { ...basic(), previous_response_id: 'p', conversation: 'c' }],
    ['tool-choice-undeclared', { ...basic(), tool_choice: { type: 'function', name: 'missing' } }],
    ['all-nulls', { model: 'gpt-4.1', input: null, instructions: null, tools: null, tool_choice: null, reasoning: null, stream: null, temperature: null }],
  ]) {
    const result = await call('POST', '/responses', payload)
    log(`p2 ${label} ${result.status} ${text(result).slice(0, 140)}`)
  }
}

// p3: create order.
{
  const remote = { type: 'input_image', image_url: 'https://example.test/a.png' }
  for (const [label, payload] of [
    ['unknown+remote', { model: 'unknown-model', input: [{ type: 'message', role: 'user', content: [remote] }] }],
    ['orphan-output-remote', { model: 'gpt-4.1', input: [{ type: 'function_call_output', call_id: 'orphan', output: [{ ...remote }] }] }],
    ['unknown', { model: 'unknown-model', input: 'hi' }],
    ['chat-only', { model: 'chat-only', input: 'hi' }],
    ['messages-only', { model: 'messages-only', input: 'hi' }],
    ['dash-model', { model: 'gpt-4-1', input: 'hi' }],
  ]) {
    const result = await call('POST', '/responses', payload)
    log(`p3 ${label} ${result.status} body=${text(result).slice(0, 140)} upstream=${result.captured ? result.captured.url : 'none'}`)
  }
}

// p4: schema annotations and apply_patch shim.
{
  const schemaPayload = {
    model: 'gpt-4.1',
    input: 'hi',
    tools: [
      { type: 'function', name: 'f', strict: null, parameters: { type: 'object', title: 'T', properties: { title: { type: 'string', title: 'in' } }, $defs: { title: { type: 'string', title: 'def' } }, enum: [{ title: 'kept' }] } },
      { type: 'custom', name: 'apply_patch', description: 'old', format: { type: 'grammar', syntax: 'lark', definition: 'start: /.+/' } },
    ],
  }
  const original = configStore.isFunctionApplyPatchEnabled
  for (const enabled of [true, false]) {
    configStore.isFunctionApplyPatchEnabled = () => enabled
    const result = await call('POST', '/responses', schemaPayload)
    log(`p4 apply-patch=${enabled} ${result.status} ${result.captured?.body}`)
  }
  configStore.isFunctionApplyPatchEnabled = original
}

// p5: validation bounds/enums.
{
  for (const [label, payload] of [
    ['temperature-2.01', { ...basic(), temperature: 2.01 }],
    ['top-p-1.01', { ...basic(), top_p: 1.01 }],
    ['max-output-1.5', { ...basic(), max_output_tokens: 1.5 }],
    ['input-image-neither', { ...basic(), input: [{ type: 'message', role: 'user', content: [{ type: 'input_image' }] }] }],
    ['input-file-data-no-name', { ...basic(), input: [{ type: 'message', role: 'user', content: [{ type: 'input_file', file_data: 'x' }] }] }],
    ['function-output-null-call', { ...basic(), input: [{ type: 'function_call_output', call_id: null, output: 'x' }] }],
    ['unknown-item', { ...basic(), input: [{ type: 'novel_item', x: 1 }] }],
    ['x-search-choice', { ...basic(), tool_choice: { type: 'x_search' } }],
  ]) {
    const result = await call('POST', '/responses', payload)
    log(`p5 ${label} ${result.status} ${text(result).slice(0, 140)}`)
  }
}

// p6: headers.
{
  const cases = [
    ['string', { ...basic(), input: 'hi' }, {}],
    ['assistant', { ...basic(), input: [{ type: 'message', role: 'assistant', content: 'hi' }] }, {}],
    ['no-role', { ...basic(), input: [{ type: 'function_call_output', call_id: 'c', output: 'x' }] }, {}],
    ['override-agent', { ...basic(), input: 'hi' }, { 'x-interaction-type': 'conversation-agent' }],
    ['override-user', { ...basic(), input: [{ type: 'message', role: 'assistant', content: 'hi' }] }, { 'x-interaction-type': 'conversation-user' }],
    ['context', basic(), { 'x-interaction-id': 'i1', 'x-session-id': 's1', 'x-client-machine-id': 'm1', 'openai-beta': 'x' }],
    ['marker', { ...basic(), input: [{ type: 'message', role: 'user', content: `a ${marker} b` }] }, {}],
    ['vision-message', { ...basic(), input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', file_id: 'f' }] }] }, {}],
    ['vision-tool-output', { ...basic(), input: [{ type: 'function_call', call_id: 'c', name: 'f', arguments: '{}' }, { type: 'function_call_output', call_id: 'c', output: [{ type: 'input_image', file_id: 'f' }] }] }, {}],
  ]
  for (const [label, payload, headers] of cases) {
    const result = await call('POST', '/responses', payload, headers)
    const h = result.captured?.headers ?? {}
    const picked = {}
    for (const name of ['x-initiator', 'x-interaction-type', 'x-interaction-id', 'x-agent-task-id', 'x-client-session-id', 'x-client-machine-id', 'copilot-vision-request', 'openai-beta', 'x-github-api-version']) {
      if (h[name] !== undefined) picked[name] = h[name]
    }
    log(`p6 ${label} ${result.status} ${JSON.stringify(picked)} body=${result.captured?.body}`)
  }
}

// p7: built-in tools.
{
  const tools = [
    { type: 'web_search', filters: { allowed_domains: ['example.test'] }, user_location: { type: 'approximate', city: 'X' }, search_context_size: 'high' },
    { type: 'web_search_preview', search_context_size: 'low' },
    { type: 'web_search_2025_08_26' },
    { type: 'x_search', allowed_x_handles: ['x'] },
    { type: 'file_search', vector_store_ids: ['v'] },
    { type: 'code_interpreter', container: { type: 'auto' } },
    { type: 'image_generation', size: '1024x1024' },
    { type: 'mcp', server_label: 'm', server_url: 'https://mcp.example.test' },
    { type: 'local_shell' },
    { type: 'shell' },
    { type: 'computer_use_preview', display_width: 1, display_height: 1, environment: 'linux' },
    { type: 'apply_patch' },
    { type: 'custom', name: 'c', format: { type: 'text' } },
  ]
  const result = await call('POST', '/responses', { ...basic(), tools })
  log(`p7 builtins ${result.status} body=${result.captured?.body}`)
}

// p8: shaping (store, filter, phase, filter, floor, stream null, effort clamp).
{
  const payload = {
    model: 'grok-4.5',
    input: [
      { type: 'item_reference', id: 'r' },
      { type: 'function_call_output', call_id: 'orphan', output: 'x' },
      { type: 'function_call', call_id: 'c', name: 'f', arguments: '{}' },
      { type: 'function_call_output', call_id: 'c', output: 'x' },
      { type: 'message', role: 'assistant', content: 'a', phase: 'commentary' },
    ],
    store: true,
    max_output_tokens: 5,
    stream: null,
    temperature: 0.5,
    top_p: 0.5,
    reasoning: { effort: 'xhigh', summary: 'auto' },
    metadata: { k: 'v' },
    previous_response_id: 'resp_prev',
  }
  const result = await call('POST', '/responses', payload)
  log(`p8 shape ${result.status} body=${result.captured?.body}`)
  const streamResult = await call(
    'POST',
    '/responses',
    { ...basic(), stream: true },
    {},
    { status: 200, contentType: 'text/event-stream', body: 'id: 7\nevent: message\ndata: {"a":1}\n\n' },
  )
  log(`p8 stream ${streamResult.status} type=${streamResult.body.length > 0 ? 'sse' : 'empty'} body=${JSON.stringify(streamResult.body)}`)
}

const dir = path.join(root, 'docs', 'evidence', '0008-responses-passthrough', 'probes')
fs.mkdirSync(dir, { recursive: true })
const out = lines.join('\n') + '\n'
fs.writeFileSync(path.join(dir, 'p1-p8.out.txt'), out)
console.log(`wrote docs/evidence/0008-responses-passthrough/probes/p1-p8.out.txt sha256=${crypto.createHash('sha256').update(out).digest('hex')}`)
