import crypto from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { configureUpstreamRequestQueue } from 'ghc-proxy/src/clients/factory.ts'
import { createServer } from 'ghc-proxy/src/server.ts'
import { authStore, modelCache, runtimeStore } from 'ghc-proxy/src/state/index.ts'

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

authStore.copilotToken = 'fixture-copilot-token'
authStore.copilotTokenExpiresAt = Date.now() + 60 * 60 * 1000
authStore.copilotTokenLastRefreshAt = Date.now()
authStore.copilotTokenLastRefreshSucceeded = true
authStore.accountType = 'individual'
authStore.manualApprove = false
authStore.rateLimitSeconds = undefined
authStore.rateLimitWait = false
authStore.upstream = 'github'
modelCache.cacheModels({ data: structuredClone(catalog) })
configureUpstreamRequestQueue({ maxRetries: 0 })

const marker = '__SUBAGENT_MARKER__{"agent_id":"agent-1","session_id":"sess-1"}'
const json = (value) => JSON.stringify(value)

const req = (method, requestPath, body = null, headers = {}) => ({
  method,
  path: requestPath,
  headers: body === null ? headers : { 'content-type': 'application/json', ...headers },
  body,
})

const response = (status, body, { contentType = 'application/json', headers = {} } = {}) => ({
  mode: 'response',
  status,
  contentType,
  headers,
  body,
})

function upstreamResponse(spec) {
  return async () => {
    if (spec.mode === 'timeout') {
      throw new DOMException('The operation timed out.', 'TimeoutError')
    }
    if (spec.mode === 'refused') {
      throw new TypeError('fetch failed')
    }
    if (spec.mode !== 'response') {
      throw new Error(`unexpected upstream mode ${spec.mode}`)
    }
    const headers = { ...(spec.headers ?? {}) }
    if (spec.contentType && !Object.keys(headers).some((key) => key.toLowerCase() === 'content-type')) {
      headers['content-type'] = spec.contentType
    }
    return new Response(spec.body ?? '', { status: spec.status, headers })
  }
}

function contentTypeOf(responseObject) {
  const raw = responseObject.headers.get('content-type') ?? ''
  return raw.split(';')[0].trim()
}

function fixtureHeaders(responseObject) {
  const headers = {}
  for (const [name, value] of responseObject.headers) {
    if (name === 'content-type' || name === 'content-length' || name === 'transfer-encoding' || name === 'date') {
      continue
    }
    if (name === 'vary' || name === 'x-request-id') {
      continue
    }
    headers[name] = value
  }
  return headers
}

const selectedRequestHeaders = [
  'content-type',
  'x-github-api-version',
  'x-initiator',
  'x-interaction-type',
  'x-interaction-id',
  'x-agent-task-id',
  'x-parent-agent-id',
  'x-client-session-id',
  'x-client-machine-id',
  'copilot-vision-request',
]

function capturedRequestHeaders(request) {
  const headers = {}
  for (const name of selectedRequestHeaders) {
    const value = request.headers.get(name)
    if (value !== null) headers[name] = value
  }
  return headers
}

function diffOps(a, b, pointer = '') {
  const ops = []
  if (a === b) return ops
  if (a === null || b === null || typeof a !== typeof b || Array.isArray(a) !== Array.isArray(b) || typeof a !== 'object' || typeof b !== 'object') {
    ops.push({ op: 'replace', path: pointer || '', value: b })
    return ops
  }
  if (Array.isArray(a)) {
    if (a.length !== b.length || JSON.stringify(a) !== JSON.stringify(b)) {
      ops.push({ op: 'replace', path: pointer || '', value: b })
    }
    return ops
  }
  for (const key of Object.keys(a)) {
    if (!Object.prototype.hasOwnProperty.call(b, key)) {
      ops.push({ op: 'remove', path: pointer + '/' + key.replaceAll('~', '~0').replaceAll('/', '~1') })
    }
  }
  for (const key of Object.keys(b)) {
    const ptr = pointer + '/' + key.replaceAll('~', '~0').replaceAll('/', '~1')
    if (!Object.prototype.hasOwnProperty.call(a, key)) {
      ops.push({ op: 'add', path: ptr, value: b[key] })
    } else {
      ops.push(...diffOps(a[key], b[key], ptr))
    }
  }
  return ops
}

function blankRuntimeMessage(body) {
  const parsed = JSON.parse(body)
  if (parsed && typeof parsed === 'object' && parsed.error && typeof parsed.error === 'object') {
    parsed.error.message = ''
  }
  return JSON.stringify(parsed)
}

function applyUpstreamTransform(body, transform) {
  if (!transform) return body
  const parsed = JSON.parse(body)
  return JSON.stringify(transform(parsed))
}

function transformLegacy(payload) {
  if (payload.reasoning && Object.prototype.hasOwnProperty.call(payload.reasoning, 'generate_summary')) {
    const value = payload.reasoning.generate_summary
    delete payload.reasoning.generate_summary
    payload.reasoning.summary = value
  }
  delete payload.prompt_cache_retention
  return payload
}

async function runCase(spec) {
  runtimeStore.requests.reset()
  let captured = null
  globalThis.fetch = async (input, init) => {
    const request = new Request(input, init)
    const url = new URL(request.url)
    captured = {
      method: request.method,
      pathAndQuery: url.pathname + url.search,
      headers: capturedRequestHeaders(request),
      body: request.method === 'GET' || request.method === 'DELETE' ? null : await request.text(),
    }
    return upstreamResponse(spec.upstream)()
  }
  try {
    const app = createServer({ logRequests: false })
    const headers = new Headers(spec.request.headers)
    const init = {
      method: spec.request.method,
      headers,
      body: spec.request.body === null ? undefined : spec.request.body,
    }
    const responseObject = await app.handle(new Request(`http://localhost${spec.request.path}`, init))
    const body = await responseObject.text()
    return {
      captured,
      oracle: {
        status: responseObject.status,
        contentType: contentTypeOf(responseObject),
        headers: fixtureHeaders(responseObject),
        body,
      },
    }
  } finally {
    globalThis.fetch = undefined
  }
}

function responseExpected(oracle, deltas = [], blankMessage = false) {
  return {
    status: oracle.status,
    contentType: oracle.contentType,
    headers: { ...oracle.headers },
    body: blankMessage ? blankRuntimeMessage(oracle.body) : oracle.body,
    deltas,
  }
}

function isJson(text) {
  if (!text || text.trim().length === 0) return false
  try {
    JSON.parse(text)
    return true
  } catch {
    return false
  }
}

const cases = []
const add = (name, spec) => cases.push([name, spec])

// input_tokens cases.
add('input-tokens-minimal', {
  request: req('POST', '/responses/input_tokens', json({ input: 'hi' })),
  upstream: response(200, json({ object: 'response.input_tokens', input_tokens: 12 })),
})
add('input-tokens-unknown-model', {
  request: req('POST', '/responses/input_tokens', json({ model: 'unknown-model', input: 'hi' })),
  upstream: response(200, json({ object: 'response.input_tokens', input_tokens: 12 })),
})
add('input-tokens-store-marker', {
  request: req('POST', '/responses/input_tokens', json({
    model: 'gpt-4.1',
    input: [
      { type: 'item_reference', id: 'ref_keep' },
      { type: 'message', role: 'user', content: `hello ${marker}` },
    ],
    store: true,
    temperature: 0.2,
    max_output_tokens: 1,
  })),
  upstream: response(200, json({ object: 'response.input_tokens', input_tokens: 12 })),
})
add('input-tokens-image-header', {
  request: req('POST', '/responses/input_tokens', json({
    model: 'gpt-4.1',
    input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', file_id: 'file_1' }] }],
  })),
  upstream: response(200, json({ object: 'response.input_tokens', input_tokens: 12 })),
})
add('input-tokens-prompt', {
  request: req('POST', '/responses/input_tokens', json({ model: 'gpt-4.1', input: 'hi', prompt: { id: 'p' } })),
  upstream: response(200, json({ object: 'response.input_tokens', input_tokens: 12 })),
  expectedNoCall: true,
  expectedResponse: {
    status: 400,
    contentType: 'application/json',
    headers: {},
    body: json({ error: { message: 'The prompt field is not supported by the Responses API.', type: 'invalid_request_error', param: 'prompt' } }),
  },
  deltas: ['deprecated-dropped'],
})
add('input-tokens-prompt-cache-retention', {
  request: req('POST', '/responses/input_tokens', json({
    model: 'gpt-4.1',
    input: 'hi',
    prompt_cache_retention: '24h',
  })),
  upstream: response(200, json({ object: 'response.input_tokens', input_tokens: 12 })),
  transform: transformLegacy,
  deltas: ['deprecated-dropped'],
})
add('input-tokens-generate-summary', {
  request: req('POST', '/responses/input_tokens', json({
    model: 'gpt-4.1',
    input: 'hi',
    reasoning: { generate_summary: 'concise' },
  })),
  upstream: response(200, json({ object: 'response.input_tokens', input_tokens: 12 })),
  transform: transformLegacy,
  deltas: ['legacy-upgrade'],
})
add('input-tokens-v1-trailing-slash', {
  request: req('POST', '/v1/responses/input_tokens/', json({ input: 'hi' })),
  upstream: response(200, json({ object: 'response.input_tokens', input_tokens: 12 })),
})
add('input-tokens-201', {
  request: req('POST', '/responses/input_tokens', json({ input: 'hi' })),
  upstream: response(201, json({ object: 'response.input_tokens', input_tokens: 12 })),
})
add('input-tokens-empty-body', {
  request: req('POST', '/responses/input_tokens', json({ input: 'hi' })),
  upstream: response(200, '', { contentType: 'application/json' }),
  deltas: ['runtime-error-message'],
  blankMessage: true,
})
add('input-tokens-upstream-empty-error', {
  request: req('POST', '/responses/input_tokens', json({ input: 'hi' })),
  upstream: response(500, '', { contentType: 'application/json' }),
})
add('input-tokens-upstream-429-queue-pending', {
  request: req('POST', '/responses/input_tokens', json({ input: 'hi' })),
  upstream: response(429, '[1,2]', { contentType: 'application/json' }),
  queuePending: true,
})

// Retrieve cases.
add('retrieve-basic', {
  request: req('GET', '/responses/resp_1'),
  upstream: response(200, '{ "id" : "resp_1", "object" : "response", "status" : "completed", "output" : [] }'),
})
add('retrieve-v1-trailing-slash', {
  request: req('GET', '/v1/responses/resp_1/'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-query-rebuild', {
  request: req('GET', '/responses/resp_1?include=a,b&include=c&starting_after=2&include_obfuscation=false&stream=false&foo=1'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-starting-after-max-safe', {
  request: req('GET', '/responses/resp_1?starting_after=9007199254740991'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-starting-after-unsafe-above', {
  request: req('GET', '/responses/resp_1?starting_after=9007199254740993'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-starting-after-hex-rounding', {
  request: req('GET', '/responses/resp_1?starting_after=0x200000000000011'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-starting-after-1e15', {
  request: req('GET', '/responses/resp_1?starting_after=1e15'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-starting-after-1e21', {
  request: req('GET', '/responses/resp_1?starting_after=1e21'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-starting-after-large', {
  request: req('GET', '/responses/resp_1?starting_after=12345678901234567'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-starting-after-neg-zero', {
  request: req('GET', '/responses/resp_1?starting_after=-0'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-starting-after-fraction', {
  request: req('GET', '/responses/resp_1?starting_after=1.5e-7'),
  upstream: response(200, json({ id: 'resp_1' })),
  expectNoCall: true,
})
add('retrieve-encoded-id', {
  request: req('GET', '/responses/resp_a%2Fb'),
  upstream: response(200, json({ id: 'resp_a/b', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-id-plus', {
  request: req('GET', '/responses/resp_a+b'),
  upstream: response(200, json({ id: 'resp_a+b', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-diagnostic-headers-2xx', {
  request: req('GET', '/responses/resp_1'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] }), {
    headers: {
      'x-github-request-id': 'github-req-2xx',
      'x-ratelimit-remaining': '7',
      'x-request-id': 'upstream-req-2xx',
      'retry-after': '4',
    },
  }),
  expectedHeaders: {
    'x-github-request-id': 'github-req-2xx',
    'x-ratelimit-remaining': '7',
    'x-request-id': 'upstream-req-2xx',
    'retry-after': '4',
  },
  deltas: ['diagnostic-headers'],
})
add('retrieve-context-headers', {
  request: req('GET', '/responses/resp_1', null, {
    'x-session-id': 'sess-client-alias',
    'x-client-session-id': 'sess-client',
    'x-client-machine-id': 'machine-client',
    'x-interaction-id': 'interaction-client',
  }),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-stream-true', {
  request: req('GET', '/responses/resp_1?stream=true'),
  upstream: response(200, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
  expectNoCall: true,
})
add('retrieve-invalid-starting-after', {
  request: req('GET', '/responses/resp_1?starting_after=-1'),
  upstream: response(200, json({ id: 'resp_1' })),
  expectNoCall: true,
})
add('retrieve-invalid-obfuscation', {
  request: req('GET', '/responses/resp_1?include_obfuscation=maybe'),
  upstream: response(200, json({ id: 'resp_1' })),
  expectNoCall: true,
})
add('retrieve-201', {
  request: req('GET', '/responses/resp_1'),
  upstream: response(201, json({ id: 'resp_1', object: 'response', status: 'completed', output: [] })),
})
add('retrieve-204-empty', {
  request: req('GET', '/responses/resp_1'),
  upstream: response(204, ''),
  deltas: ['runtime-error-message'],
  blankMessage: true,
})
add('retrieve-upstream-404-structured', {
  request: req('GET', '/responses/resp_missing'),
  upstream: response(404, json({ error: { message: 'not found', type: 'invalid_request_error', code: 'not_found' } }), {
    headers: { 'retry-after': '3' },
  }),
})
add('retrieve-upstream-empty-error', {
  request: req('GET', '/responses/resp_1'),
  upstream: response(500, '', { contentType: 'application/json' }),
})
add('retrieve-upstream-text', {
  request: req('GET', '/responses/resp_1'),
  upstream: response(502, '  bad gateway  \n', { contentType: 'text/plain' }),
})
add('retrieve-timeout', {
  request: req('GET', '/responses/resp_1'),
  upstream: { mode: 'timeout' },
})
add('retrieve-refused', {
  request: req('GET', '/responses/resp_1'),
  upstream: { mode: 'refused' },
  deltas: ['runtime-error-message'],
  blankMessage: true,
})

// input_items cases.
add('input-items-rebuild', {
  request: req('GET', '/responses/resp_1/input_items?order=desc&limit=50&after=cursor&include=a,b&include=c&unknown=1'),
  upstream: response(200, json({ object: 'list', data: [], first_id: null, last_id: null, has_more: false })),
})
add('input-items-v1-trailing-slash', {
  request: req('GET', '/v1/responses/resp_1/input_items/'),
  upstream: response(200, json({ object: 'list', data: [], first_id: null, last_id: null, has_more: false })),
})
add('input-items-limit-1', {
  request: req('GET', '/responses/resp_1/input_items?limit=1'),
  upstream: response(200, json({ object: 'list', data: [], first_id: null, last_id: null, has_more: false })),
})
add('input-items-limit-100', {
  request: req('GET', '/responses/resp_1/input_items?limit=100'),
  upstream: response(200, json({ object: 'list', data: [], first_id: null, last_id: null, has_more: false })),
})
add('input-items-limit-0', {
  request: req('GET', '/responses/resp_1/input_items?limit=0'),
  upstream: response(200, json({ object: 'list', data: [] })),
  expectNoCall: true,
})
add('input-items-limit-101', {
  request: req('GET', '/responses/resp_1/input_items?limit=101'),
  upstream: response(200, json({ object: 'list', data: [] })),
  expectNoCall: true,
})
add('input-items-limit-x', {
  request: req('GET', '/responses/resp_1/input_items?limit=x'),
  upstream: response(200, json({ object: 'list', data: [] })),
  expectNoCall: true,
})
add('input-items-order-bad', {
  request: req('GET', '/responses/resp_1/input_items?order=sideways'),
  upstream: response(200, json({ object: 'list', data: [] })),
  expectNoCall: true,
})
add('input-items-upstream-404-structured', {
  request: req('GET', '/responses/resp_missing/input_items'),
  upstream: response(404, json({ error: { message: 'missing', type: 'invalid_request_error', code: 'not_found' } })),
})
add('input-items-upstream-empty-error', {
  request: req('GET', '/responses/resp_1/input_items'),
  upstream: response(500, '', { contentType: 'application/json' }),
})
add('input-items-upstream-529-queue-pending', {
  request: req('GET', '/responses/resp_1/input_items'),
  upstream: response(529, json({ error: { message: 'busy', type: 'overloaded_error' } })),
  queuePending: true,
})

// DELETE cases.
add('delete-basic', {
  request: req('DELETE', '/responses/resp_1'),
  upstream: response(200, json({ id: 'resp_1', object: 'response.deleted', deleted: true })),
})
add('delete-v1-drops-query', {
  request: req('DELETE', '/v1/responses/resp_1?include=a&stream=true'),
  upstream: response(200, json({ id: 'resp_1', object: 'response.deleted', deleted: true })),
})
add('delete-upstream-404-structured', {
  request: req('DELETE', '/responses/resp_missing'),
  upstream: response(404, json({ error: { message: 'missing', type: 'invalid_request_error', code: 'not_found' } })),
})
add('delete-upstream-empty-error', {
  request: req('DELETE', '/responses/resp_1'),
  upstream: response(500, '', { contentType: 'application/json' }),
})

for (const [name, spec] of cases) {
  runtimeStore.requests.reset()
  const { captured, oracle } = await runCase(spec)
  if (spec.expectNoCall && captured) {
    throw new Error(`${name}: expected no upstream call, got ${captured.method} ${captured.pathAndQuery}`)
  }
  if (!spec.expectNoCall && !captured) {
    throw new Error(`${name}: expected upstream call`)
  }

  const deltas = [...(spec.deltas ?? [])]
  if (spec.queuePending) {
    if (!oracle.headers['retry-after']) {
      throw new Error(`${name}: ghc-proxy did not synthesize retry-after`)
    }
    // Queue jitter makes ghc-proxy synthesize 1 or 2; the bytes must be deterministic for
    // the committed manifest. The queue-pending delta removes the header from the expected response.
    oracle.headers['retry-after'] = '1'
    deltas.push('queue-pending')
  }

  const expectedHeaders = { ...oracle.headers }
  if (spec.queuePending) {
    delete expectedHeaders['retry-after']
  }

  const verbatimBody = spec.upstream.mode === 'response'
    && spec.upstream.status >= 200
    && spec.upstream.status < 300
    && !spec.expectNoCall
    && isJson(spec.upstream.body)
      ? spec.upstream.body
      : undefined
  const expectedResponse = spec.expectedResponse ?? {
    status: oracle.status,
    contentType: oracle.contentType,
    headers: spec.expectedHeaders ?? expectedHeaders,
    body: verbatimBody ?? (spec.blankMessage ? blankRuntimeMessage(oracle.body) : oracle.body),
  }
  if (spec.expectedResponse === undefined
    && verbatimBody !== undefined
    && verbatimBody !== oracle.body
    && !deltas.includes('responses-response-bytes')) {
    deltas.push('responses-response-bytes')
  }
  const responseDeltas = []
  for (const id of deltas) {
    const patch = diffOps(oracle, expectedResponse)
    if (patch.length > 0) responseDeltas.push({ id, patch })
  }
  const upstreamOracle = captured === null
    ? null
    : {
        method: captured.method,
        pathAndQuery: captured.pathAndQuery,
        headers: captured.headers,
        body: captured.body,
      }
  const upstreamExpected = upstreamOracle === null || spec.expectedNoCall
    ? null
    : {
        ...upstreamOracle,
        body: applyUpstreamTransform(upstreamOracle.body, spec.transform),
      }
  const upstreamDeltas = []
  if (upstreamOracle !== null && upstreamExpected !== null && upstreamExpected.body !== upstreamOracle.body) {
    const patch = diffOps(
      {
        method: upstreamOracle.method,
        pathAndQuery: upstreamOracle.pathAndQuery,
        headers: upstreamOracle.headers,
        body: JSON.parse(upstreamOracle.body),
      },
      {
        method: upstreamExpected.method,
        pathAndQuery: upstreamExpected.pathAndQuery,
        headers: upstreamExpected.headers,
        body: JSON.parse(upstreamExpected.body),
      },
    )
    upstreamDeltas.push({ id: deltas[0] ?? 'responses-schema-annotation-scope', patch })
  }
  const expected = {
    ...expectedResponse,
    deltas: responseDeltas,
    expectUpstreamCall: !spec.expectNoCall && !spec.expectedNoCall,
    upstreamOracle,
    upstream: upstreamExpected,
    upstreamDeltas,
  }

  const fixtureDir = path.join('tests', 'Ghcp.HostTests', 'Fixtures', 'ResponsesResources')
  emit(path.join(fixtureDir, `${name}.request.json`), JSON.stringify(spec.request, null, 2) + '\n')
  emit(path.join(fixtureDir, `${name}.upstream.json`), JSON.stringify(spec.upstream, null, 2) + '\n')
  emit(path.join(fixtureDir, `${name}.oracle.json`), JSON.stringify(oracle, null, 2) + '\n')
  emit(path.join(fixtureDir, `${name}.expected.json`), JSON.stringify(expected, null, 2) + '\n')
}

console.log(`cases ${cases.length}`)
