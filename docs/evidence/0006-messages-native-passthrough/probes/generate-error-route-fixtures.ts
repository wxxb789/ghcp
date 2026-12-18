import fs from 'node:fs'
import path from 'node:path'
import { configureUpstreamRequestQueue } from 'file:///Q:/repos/ghc-proxy/src/clients/factory.ts'
import { throwUpstreamError } from 'file:///Q:/repos/ghc-proxy/src/lib/error.ts'
import { createServer, toErrorResponse } from 'file:///Q:/repos/ghc-proxy/src/server.ts'
import { authStore, modelCache } from 'file:///Q:/repos/ghc-proxy/src/state/index.ts'

const dir = 'Q:/repos/ghcp-wt/g0006/tests/Ghcp.HostTests/Fixtures/ErrorDialect'
fs.mkdirSync(dir, { recursive: true })

const json = (value) => JSON.stringify(value)
const basicMessages = () => json({ model: 'claude-opus-5.5', max_tokens: 64, messages: [{ role: 'user', content: 'hi' }] })
const basicChat = () => json({ model: 'gpt-4.1', messages: [{ role: 'user', content: 'hi' }] })

const catalog = {
  object: 'list',
  data: [
    {
      id: 'claude-opus-5.5',
      vendor: 'Anthropic',
      name: 'Claude Opus 5.5',
      supported_endpoints: ['/chat/completions', '/v1/messages', '/responses'],
      capabilities: {
        supports: {
          tool_calls: true,
          vision: true,
          adaptive_thinking: true,
          structured_outputs: true,
          reasoning_effort: ['low', 'medium', 'high'],
        },
        limits: { max_output_tokens: 32000 },
      },
    },
    {
      id: 'claude-sonnet-5',
      name: 'Claude Sonnet 5',
      supported_endpoints: ['/chat/completions'],
      capabilities: { supports: {}, limits: {} },
    },
    {
      id: 'claude-sonnet-4.5',
      vendor: null,
      name: 'Claude Sonnet 4.5',
      supported_endpoints: ['/v1/messages'],
      capabilities: { supports: { structured_outputs: true }, limits: {} },
    },
    {
      id: 'claude-haiku-4.5',
      vendor: 'Anthropic',
      name: 'Claude Haiku 4.5',
      supported_endpoints: ['/chat/completions', '/v1/messages'],
      capabilities: { limits: { max_output_tokens: 32000 } },
    },
    {
      id: 'gpt-4.1',
      name: 'GPT-4.1',
      supported_endpoints: ['/chat/completions'],
      capabilities: { supports: {}, limits: {} },
    },
  ],
}

authStore.copilotToken = 'fixture-copilot-token'
authStore.copilotTokenExpiresAt = Date.now() + 60 * 60 * 1000
authStore.copilotTokenLastRefreshAt = Date.now()
authStore.copilotTokenLastRefreshSucceeded = true
authStore.accountType = 'individual'
authStore.manualApprove = false
authStore.rateLimitSeconds = undefined
authStore.rateLimitWait = false
authStore.upstream = 'github'
modelCache.cacheModels(structuredClone(catalog))

// Mirrors ghc-proxy's default queue retry policy (1 retry) except where a case
// explicitly configures maxRetries: 0 for the route-level queue-pending oracle.
const realRandom = Math.random
const realFetch = globalThis.fetch

function write(name, { request, upstream, oracle, expected }) {
  fs.writeFileSync(path.join(dir, `${name}.request.json`), JSON.stringify(request, null, 2) + '\n')
  fs.writeFileSync(path.join(dir, `${name}.upstream.json`), JSON.stringify(upstream, null, 2) + '\n')
  fs.writeFileSync(path.join(dir, `${name}.oracle.json`), JSON.stringify(oracle, null, 2) + '\n')
  fs.writeFileSync(path.join(dir, `${name}.expected.json`), JSON.stringify(expected, null, 2) + '\n')
}

const req = (method, route, body, headers = {}) => ({
  method,
  path: route,
  headers: { 'content-type': 'application/json', ...headers },
  body,
})

function contentTypeOf(response) {
  const raw = response.headers.get('content-type') ?? ''
  return raw.split(';')[0].trim()
}

function fixtureHeaders(response) {
  const headers = {}
  for (const [name, value] of response.headers) {
    if (name === 'content-type' || name === 'content-length' || name === 'transfer-encoding' || name === 'date') {
      continue
    }
    // ghc-proxy's CORS hook adds Vary: Origin; CORS is out of scope for Goal 0006 (it lands with 0016).
    if (name === 'vary') {
      continue
    }
    // ghc-proxy generates its own per-request correlation id; diagnostics are recorded through the
    // upstream response on the expected side and compared textually by the tests.
    if (name === 'x-request-id') {
      continue
    }
    headers[name] = value
  }
  return headers
}

function snapshot(response) {
  return {
    status: response.status,
    contentType: contentTypeOf(response),
    headers: fixtureHeaders(response),
    body: response.bodyText,
  }
}

async function readResponse(response) {
  return {
    status: response.status,
    contentType: contentTypeOf(response),
    headers: fixtureHeaders(response),
    body: await response.text(),
  }
}

function responseFixture(status, errorBody, { contentType = 'application/json', headers = {}, deltas = [] } = {}) {
  return {
    status,
    contentType,
    headers,
    body: typeof errorBody === 'string' ? errorBody : json(errorBody),
    deltas,
  }
}

const anthropicErrorBody = (error) => json({ type: 'error', error })

// Runs a request through ghc-proxy's real createServer with the given fetch stub.
async function runRoute(requestSpec, upstream) {
  let stub = async () => {
    throw new Error(`fixture ${requestSpec.path} made an unexpected upstream call`)
  }
  if (upstream !== undefined) {
    stub = upstream
  }
  globalThis.fetch = async (input, init) => {
    const request = new Request(input, init)
    return await stub(request)
  }
  try {
    const app = createServer({ logRequests: false })
    const headers = new Headers(requestSpec.headers)
    const init = {
      method: requestSpec.method,
      headers,
      body: requestSpec.body === null || requestSpec.body === undefined ? undefined : requestSpec.body,
    }
    const response = await app.handle(new Request(`http://localhost${requestSpec.path}`, init))
    return await readResponse(response)
  } finally {
    globalThis.fetch = realFetch
  }
}

// Runs the direct throwUpstreamError -> toErrorResponse oracle (no queue) for 429/529.
async function directUpstreamError({ status, body, headers = {}, message, requestPath, contentType = 'application/json' }) {
  const response = new Response(body, {
    status,
    headers: { 'content-type': contentType, ...headers },
  })
  let error
  try {
    await throwUpstreamError(message, response)
  } catch (caught) {
    error = caught
  }
  const request = new Request(`http://localhost${requestPath}`, { method: 'POST' })
  const out = toErrorResponse({ code: 'HTTP', error, request })
  return await readResponse(out)
}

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
    return new Response(spec.body ?? '', {
      status: spec.status,
      headers,
    })
  }
}

function withUpstream(headers = {}, body) {
  return {
    status: 200,
    contentType: 'application/json',
    headers,
    body,
  }
}

function routeExpected(oracle, { status, body, headers, deltas = [] } = {}) {
  return {
    status: status ?? oracle.status,
    contentType: oracle.contentType,
    headers: headers ?? oracle.headers,
    body: body ?? oracle.body,
    deltas,
  }
}

function blankRuntimeMessage(oracle) {
  const parsed = JSON.parse(oracle.body)
  parsed.error.message = ''
  return JSON.stringify(parsed)
}

function diagnosticHeaders(upstreamHeaders) {
  const headers = {}
  for (const name of ['retry-after', 'x-ratelimit-remaining', 'x-github-request-id', 'x-request-id']) {
    if (upstreamHeaders[name] !== undefined) {
      headers[name] = upstreamHeaders[name]
    }
  }
  return headers
}

// 1. invalid JSON on Messages
{
  const request = req('POST', '/v1/messages', '{bad')
  const oracle = await runRoute(request, { mode: 'none' })
  write('messages-invalid-json', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 2. validation missing max_tokens
{
  const request = req('POST', '/v1/messages', json({ model: 'claude-opus-5.5', messages: [{ role: 'user', content: 'hi' }] }))
  const oracle = await runRoute(request, { mode: 'none' })
  write('messages-missing-max-tokens', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 3. unknown model pending 400 (ghc-proxy sends to chat -> 200; delta messages-non-native-pending)
{
  const request = req('POST', '/v1/messages', json({ model: 'claude-x', max_tokens: 64, messages: [{ role: 'user', content: 'hi' }] }))
  const chatResponse = json({
    id: 'chatcmpl-mock',
    object: 'chat.completion',
    created: 1,
    model: 'claude-x',
    choices: [{ index: 0, finish_reason: 'stop', message: { role: 'assistant', content: 'ok' } }],
  })
  const upstream = { mode: 'response', status: 200, contentType: 'application/json', headers: {}, body: chatResponse }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  const expected = responseFixture(
    400,
    anthropicErrorBody({
      message: 'Messages for this model are not supported until the Chat and Responses paths exist (Goal 0007).',
      type: 'invalid_request_error',
      param: 'model',
    }),
    { deltas: [{ id: 'messages-non-native-pending', patch: [] }] },
  )
  write('messages-unknown-model-pending', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { contentType: oracle.contentType, headers: oracle.headers }),
    expected,
  })
}

// 4. sonnet-4.5 format 400
{
  const request = req('POST', '/v1/messages', json({
    model: 'claude-sonnet-4.5',
    max_tokens: 64,
    output_config: { format: { type: 'json_schema', schema: {}, name: 'n' } },
    messages: [{ role: 'user', content: 'hi' }],
  }))
  const oracle = await runRoute(request, { mode: 'none' })
  write('messages-sonnet45-format-400', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 5. upstream 429 structured with diagnostic headers (direct oracle; queue is 0012)
{
  const upstreamBody = json({ error: { message: 'mock upstream error', type: 'upstream_error' } })
  const upstreamHeaders = {
    'retry-after': '7',
    'x-ratelimit-remaining': '0',
    'x-github-request-id': 'mock-request-id-0001',
    'x-request-id': 'mock-correlation-0001',
  }
  const request = req('POST', '/v1/messages', basicMessages())
  const upstream = { mode: 'response', status: 429, contentType: 'application/json', headers: upstreamHeaders, body: upstreamBody }
  const oracle = await directUpstreamError({
    status: 429,
    body: upstreamBody,
    headers: upstreamHeaders,
    message: 'Failed to create messages',
    requestPath: '/v1/messages',
  })
  const expected = routeExpected(oracle, {
    headers: diagnosticHeaders(upstreamHeaders),
    deltas: [{ id: 'diagnostic-headers', patch: [] }],
  })
  write('messages-upstream-429-structured', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected,
  })
}

// 6. upstream 429 non-structured fallback (direct oracle)
{
  const upstream = { mode: 'response', status: 429, contentType: 'application/json', headers: {}, body: '[1,2]' }
  const request = req('POST', '/v1/messages', basicMessages())
  const oracle = await directUpstreamError({
    status: 429,
    body: '[1,2]',
    message: 'Failed to create messages',
    requestPath: '/v1/messages',
  })
  write('messages-upstream-429-nonstructured', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 7. upstream 529 typed body passes through (direct oracle)
{
  const typed = json({ type: 'error', error: { message: 'busy', type: 'overloaded_error' } })
  const request = req('POST', '/v1/messages', basicMessages())
  const upstream = { mode: 'response', status: 529, contentType: 'application/json', headers: {}, body: typed }
  const oracle = await directUpstreamError({
    status: 529,
    body: typed,
    message: 'Failed to create messages',
    requestPath: '/v1/messages',
  })
  write('messages-upstream-529-typed', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 8. upstream 500 plain text fallback
{
  const request = req('POST', '/v1/messages', basicMessages())
  const upstream = { mode: 'response', status: 500, contentType: 'text/plain', headers: {}, body: '  plain boom  ' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  write('messages-upstream-500-plain', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 9. upstream 400 plain text fallback
{
  const request = req('POST', '/v1/messages', basicMessages())
  const upstream = { mode: 'response', status: 400, contentType: 'text/plain', headers: {}, body: '  x  ' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  write('messages-upstream-400-plain', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 10. upstream 401 plain text fallback (after the refresh attempt is declined)
{
  const request = req('POST', '/v1/messages', basicMessages())
  const upstream = { mode: 'response', status: 401, contentType: 'text/plain', headers: {}, body: '  x  ' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  write('messages-upstream-401-plain', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 11. upstream 200 non-JSON on non-stream request
{
  const request = req('POST', '/v1/messages', basicMessages())
  const upstream = { mode: 'response', status: 200, contentType: 'text/plain', headers: {}, body: 'not json' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  const expected = routeExpected(oracle, {
    body: blankRuntimeMessage(oracle),
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  write('messages-upstream-nonjson-200', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected,
  })
}

// 12. stream:false + SSE upstream
{
  const request = req('POST', '/v1/messages', json({ model: 'claude-opus-5.5', max_tokens: 64, stream: false, messages: [{ role: 'user', content: 'hi' }] }))
  const sse = 'event: message_start\ndata: {}\n\n'
  const upstream = { mode: 'response', status: 200, contentType: 'text/event-stream', headers: {}, body: sse }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  const expected = routeExpected(oracle, {
    body: blankRuntimeMessage(oracle),
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  write('messages-stream-false-sse-body', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected,
  })
}

// 13. stream:true + JSON upstream -> 200 empty SSE-framed response
{
  const request = req('POST', '/v1/messages', json({ model: 'claude-opus-5.5', max_tokens: 64, stream: true, messages: [{ role: 'user', content: 'hi' }] }))
  const upstreamBody = json({ id: 'msg_1', type: 'message', role: 'assistant', model: 'claude-opus-5.5', content: [] })
  const upstream = { mode: 'response', status: 200, contentType: 'application/json', headers: {}, body: upstreamBody }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  // ghc-proxy returns the empty generator response without SSE headers; ghcp's stream path
  // always sets Content-Type/Cache-Control (canonical-ir.md section 5, Response handling).
  const expected = responseFixture(200, '', {
    contentType: 'text/event-stream',
    headers: { 'cache-control': 'no-cache' },
  })
  write('messages-stream-true-json-body', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { contentType: oracle.contentType, headers: oracle.headers }),
    expected,
  })
}

// 14. Messages timeout
{
  const request = req('POST', '/v1/messages', basicMessages())
  const upstream = { mode: 'timeout' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  write('messages-timeout', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 15. Messages connection refused
{
  const request = req('POST', '/v1/messages', basicMessages())
  const upstream = { mode: 'refused' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  const expected = routeExpected(oracle, {
    body: blankRuntimeMessage(oracle),
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  write('messages-refused', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected,
  })
}

// 16. Chat invalid JSON
{
  const request = req('POST', '/chat/completions', '{bad')
  const oracle = await runRoute(request, { mode: 'none' })
  write('chat-invalid-json', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 17. Chat upstream 429 structured (direct oracle)
{
  const upstreamBody = json({ error: { message: 'mock upstream error', type: 'upstream_error' } })
  const upstreamHeaders = {
    'retry-after': '7',
    'x-ratelimit-remaining': '0',
    'x-github-request-id': 'mock-request-id-0001',
    'x-request-id': 'mock-correlation-0001',
  }
  const request = req('POST', '/chat/completions', basicChat())
  const upstream = { mode: 'response', status: 429, contentType: 'application/json', headers: upstreamHeaders, body: upstreamBody }
  const oracle = await directUpstreamError({
    status: 429,
    body: upstreamBody,
    headers: upstreamHeaders,
    message: 'Failed to create chat completions',
    requestPath: '/chat/completions',
  })
  const expected = routeExpected(oracle, {
    headers: diagnosticHeaders(upstreamHeaders),
    deltas: [{ id: 'diagnostic-headers', patch: [] }],
  })
  write('chat-upstream-429-structured', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected,
  })
}

// 18. Chat upstream 400 plain text
{
  const request = req('POST', '/chat/completions', basicChat())
  const upstream = { mode: 'response', status: 400, contentType: 'text/plain', headers: {}, body: '  bad stuff  ' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  write('chat-upstream-400-plain', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 19. Chat upstream 401 non-structured JSON
{
  const request = req('POST', '/chat/completions', basicChat())
  const upstream = { mode: 'response', status: 401, contentType: 'application/json', headers: {}, body: '{"message":"nope"}' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  write('chat-upstream-401-message-body', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 20. Chat timeout
{
  const request = req('POST', '/chat/completions', basicChat())
  const upstream = { mode: 'timeout' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  write('chat-timeout', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 21. Chat connection refused
{
  const request = req('POST', '/chat/completions', basicChat())
  const upstream = { mode: 'refused' }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  const expected = routeExpected(oracle, {
    body: blankRuntimeMessage(oracle),
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  write('chat-refused', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected,
  })
}

// 22. Unknown path OpenAI dialect
{
  const request = req('GET', '/v1/nope', null, {})
  const oracle = await runRoute(request, { mode: 'none' })
  write('unknown-route-v1-nope', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 23. Unknown Messages root path uses OpenAI dialect
{
  const request = req('GET', '/messages', null, {})
  const oracle = await runRoute(request, { mode: 'none' })
  write('unknown-route-messages-root', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 24. GET /v1/messages -> Anthropic dialect 404
{
  const request = req('GET', '/v1/messages', null, {})
  const oracle = await runRoute(request, { mode: 'none' })
  write('unknown-route-get-v1-messages', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 25. PUT /v1/messages -> 404 Anthropic dialect
{
  const request = req('PUT', '/v1/messages', basicMessages())
  const oracle = await runRoute(request, { mode: 'none' })
  write('wrong-method-put-v1-messages', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 26. Chat response without choices -> 500 (ghc-proxy answers 200 empty)
{
  const request = req('POST', '/chat/completions', basicChat())
  const upstreamBody = json({ id: 'x' })
  const upstream = { mode: 'response', status: 200, contentType: 'application/json', headers: {}, body: upstreamBody }
  const oracle = await runRoute(request, upstreamResponse(upstream))
  const expected = responseFixture(
    500,
    json({ error: { message: '', type: 'error' } }),
    {
      deltas: [
        { id: 'chat-response-no-choices', patch: [] },
        { id: 'runtime-error-message', patch: [] },
      ],
    },
  )
  write('chat-response-no-choices', {
    request,
    upstream,
    oracle: responseFixture(oracle.status, oracle.body, { contentType: oracle.contentType, headers: oracle.headers }),
    expected,
  })
}

// 27. Messages wrong content type -> 400 validation detail
{
  const request = req('POST', '/v1/messages', basicMessages(), { 'content-type': 'text/plain' })
  const oracle = await runRoute(request, { mode: 'none' })
  write('messages-wrong-content-type', {
    request,
    upstream: { mode: 'none' },
    oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
    expected: routeExpected(oracle),
  })
}

// 28/29. Route-level 429/529 with ghc-proxy's queue synthesized retry-after (maxRetries: 0).
// delta queue-pending drops the synthesized header until Goal 0012 lands the queue.
configureUpstreamRequestQueue({ maxRetries: 0 })
Math.random = () => 0.5
try {
  {
    const request = req('POST', '/v1/messages', basicMessages())
    const upstream = { mode: 'response', status: 429, contentType: 'application/json', headers: {}, body: '[1,2]' }
    const oracle = await runRoute(request, upstreamResponse(upstream))
    if (!oracle.headers['retry-after']) {
      throw new Error('ghc-proxy route 429 did not synthesize retry-after')
    }
    const expected = routeExpected(oracle, {
      headers: {},
      deltas: [{ id: 'queue-pending', patch: [] }],
    })
    write('messages-upstream-429-queue-pending', {
      request,
      upstream,
      oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
      expected,
    })
  }
  {
    const typed = json({ type: 'error', error: { message: 'busy', type: 'overloaded_error' } })
    const request = req('POST', '/v1/messages', basicMessages())
    const upstream = { mode: 'response', status: 529, contentType: 'application/json', headers: {}, body: typed }
    const oracle = await runRoute(request, upstreamResponse(upstream))
    if (!oracle.headers['retry-after']) {
      throw new Error('ghc-proxy route 529 did not synthesize retry-after')
    }
    const expected = routeExpected(oracle, {
      headers: {},
      deltas: [{ id: 'queue-pending', patch: [] }],
    })
    write('messages-upstream-529-queue-pending', {
      request,
      upstream,
      oracle: responseFixture(oracle.status, oracle.body, { headers: oracle.headers }),
      expected,
    })
  }
} finally {
  Math.random = realRandom
}

console.log('wrote fixtures')
