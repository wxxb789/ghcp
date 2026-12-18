import fs from 'node:fs'
import path from 'node:path'

const dir = 'Q:/repos/ghcp-wt/g0006/tests/Ghcp.HostTests/Fixtures/ErrorDialect'
fs.mkdirSync(dir, { recursive: true })

const json = (value) => JSON.stringify(value)
const basicMessages = () => json({ model: 'claude-opus-5.5', max_tokens: 64, messages: [{ role: 'user', content: 'hi' }] })
const basicChat = () => json({ model: 'gpt-4.1', messages: [{ role: 'user', content: 'hi' }] })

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

const response = (status, body, { contentType = 'application/json', headers = {}, deltas = [] } = {}) => ({
  status,
  contentType,
  headers,
  body,
  deltas,
})

const anthropicError = (status, error, extra = {}) => ({
  status,
  contentType: 'application/json',
  headers: extra.headers ?? {},
  body: json({ type: 'error', error }),
  deltas: extra.deltas ?? [],
})

const openaiError = (status, error, extra = {}) => ({
  status,
  contentType: 'application/json',
  headers: extra.headers ?? {},
  body: json({ error }),
  deltas: extra.deltas ?? [],
})

// 1. invalid JSON on Messages
write('messages-invalid-json', {
  request: req('POST', '/v1/messages', '{bad'),
  upstream: { mode: 'none' },
  oracle: anthropicError(400, { message: 'Bad Request', type: 'invalid_request_error' }),
  expected: anthropicError(400, { message: 'Bad Request', type: 'invalid_request_error' }),
})

// 2. validation missing max_tokens
{
  const detail = {
    path: ['max_tokens'],
    message: 'Invalid input: expected number, received undefined',
    code: 'invalid_type',
    expected: 'number',
  }
  const body = json({ model: 'claude-opus-5.5', messages: [{ role: 'user', content: 'hi' }] })
  const err = anthropicError(400, {
    message: 'Invalid request payload',
    type: 'invalid_request_error',
    param: 'anthropic.messages',
    details: [detail],
  })
  write('messages-missing-max-tokens', {
    request: req('POST', '/v1/messages', body),
    upstream: { mode: 'none' },
    oracle: err,
    expected: err,
  })
}

// 3. unknown model pending 400 (ghc-proxy sends to chat -> 200; delta messages-non-native-pending)
{
  const body = json({ model: 'claude-x', max_tokens: 64, messages: [{ role: 'user', content: 'hi' }] })
  const chatResponse = json({
    id: 'chatcmpl-mock',
    object: 'chat.completion',
    created: 1,
    model: 'claude-x',
    choices: [{ index: 0, finish_reason: 'stop', message: { role: 'assistant', content: 'ok' } }],
  })
  write('messages-unknown-model-pending', {
    request: req('POST', '/v1/messages', body),
    upstream: { mode: 'response', status: 200, contentType: 'application/json', headers: {}, body: chatResponse },
    oracle: response(200, chatResponse, { deltas: [] }),
    expected: anthropicError(
      400,
      {
        message: 'Messages for this model are not supported until the Chat and Responses paths exist (Goal 0007).',
        type: 'invalid_request_error',
        param: 'model',
      },
      { deltas: [{ id: 'messages-non-native-pending', patch: [] }] },
    ),
  })
}

// 4. sonnet-4.5 format 400
{
  const body = json({
    model: 'claude-sonnet-4.5',
    max_tokens: 64,
    output_config: { format: { type: 'json_schema', schema: {}, name: 'n' } },
    messages: [{ role: 'user', content: 'hi' }],
  })
  const err = anthropicError(400, {
    message: 'Anthropic output_config.format requires a model whose native Messages endpoint accepts output_config, or Responses endpoint support.',
    type: 'invalid_request_error',
    param: 'output_config.format',
    code: 'unsupported_output_config_format',
  })
  write('messages-sonnet45-format-400', {
    request: req('POST', '/v1/messages', body),
    upstream: { mode: 'none' },
    oracle: err,
    expected: err,
  })
}

// 5. upstream 429 structured with diagnostic headers
{
  const upstreamBody = json({ error: { message: 'mock upstream error', type: 'upstream_error' } })
  const headers = {
    'retry-after': '7',
    'x-ratelimit-remaining': '0',
    'x-github-request-id': 'mock-request-id-0001',
    'x-request-id': 'mock-correlation-0001',
  }
  const expected = anthropicError(
    429,
    { message: 'mock upstream error', type: 'upstream_error' },
    { headers },
  )
  write('messages-upstream-429-structured', {
    request: req('POST', '/v1/messages', basicMessages()),
    upstream: { mode: 'response', status: 429, contentType: 'application/json', headers, body: upstreamBody },
    oracle: expected,
    expected,
  })
}

// 6. upstream 429 non-structured fallback
{
  const content = '[1,2]'
  const expected = anthropicError(429, { message: '[1,2]', type: 'rate_limit_error' })
  write('messages-upstream-429-nonstructured', {
    request: req('POST', '/v1/messages', basicMessages()),
    upstream: { mode: 'response', status: 429, contentType: 'application/json', headers: {}, body: content },
    oracle: expected,
    expected,
  })
}

// 7. upstream 529 typed body passes through
{
  const typed = json({ type: 'error', error: { message: 'busy', type: 'overloaded_error' } })
  const expected = response(529, typed)
  write('messages-upstream-529-typed', {
    request: req('POST', '/v1/messages', basicMessages()),
    upstream: { mode: 'response', status: 529, contentType: 'application/json', headers: {}, body: typed },
    oracle: expected,
    expected,
  })
}

// 8. upstream 500 plain text fallback
{
  const expected = anthropicError(500, { message: 'plain boom', type: 'upstream_error' })
  write('messages-upstream-500-plain', {
    request: req('POST', '/v1/messages', basicMessages()),
    upstream: { mode: 'response', status: 500, contentType: 'text/plain', headers: {}, body: '  plain boom  ' },
    oracle: expected,
    expected,
  })
}

// 9. upstream 200 non-JSON on non-stream request
{
  const oracle = anthropicError(500, { message: 'SyntaxError: JSON Parse error: Unexpected identifier "not"', type: 'error' }, {
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  const expected = anthropicError(500, { message: '', type: 'error' }, {
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  write('messages-upstream-nonjson-200', {
    request: req('POST', '/v1/messages', basicMessages()),
    upstream: { mode: 'response', status: 200, contentType: 'text/plain', headers: {}, body: 'not json' },
    oracle,
    expected,
  })
}

// 10. stream:false + SSE upstream
{
  const body = json({ model: 'claude-opus-5.5', max_tokens: 64, stream: false, messages: [{ role: 'user', content: 'hi' }] })
  const sse = 'event: message_start\ndata: {}\n\n'
  const oracle = anthropicError(500, { message: 'SyntaxError: JSON Parse error: Unexpected identifier "event"', type: 'error' }, {
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  const expected = anthropicError(500, { message: '', type: 'error' }, {
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  write('messages-stream-false-sse-body', {
    request: req('POST', '/v1/messages', body),
    upstream: { mode: 'response', status: 200, contentType: 'text/event-stream', headers: {}, body: sse },
    oracle,
    expected,
  })
}

// 11. stream:true + JSON upstream -> 200 empty SSE-framed response
{
  const body = json({ model: 'claude-opus-5.5', max_tokens: 64, stream: true, messages: [{ role: 'user', content: 'hi' }] })
  const upstreamBody = json({ id: 'msg_1', type: 'message', role: 'assistant', model: 'claude-opus-5.5', content: [] })
  const expected = response(200, '', { contentType: 'text/event-stream', headers: { 'cache-control': 'no-cache' } })
  write('messages-stream-true-json-body', {
    request: req('POST', '/v1/messages', body),
    upstream: { mode: 'response', status: 200, contentType: 'application/json', headers: {}, body: upstreamBody },
    oracle: expected,
    expected,
  })
}

// 12. Messages timeout
{
  const expected = anthropicError(504, {
    message: 'Upstream request timed out before a response was received.',
    type: 'timeout_error',
  })
  write('messages-timeout', {
    request: req('POST', '/v1/messages', basicMessages()),
    upstream: { mode: 'timeout' },
    oracle: expected,
    expected,
  })
}

// 13. Messages connection refused
{
  const oracle = anthropicError(500, { message: 'fetch failed', type: 'error' }, {
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  const expected = anthropicError(500, { message: '', type: 'error' }, {
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  write('messages-refused', {
    request: req('POST', '/v1/messages', basicMessages()),
    upstream: { mode: 'refused' },
    oracle,
    expected,
  })
}

// 14. Chat invalid JSON
{
  const err = openaiError(400, { message: 'Bad Request', type: 'invalid_request_error' })
  write('chat-invalid-json', {
    request: req('POST', '/chat/completions', '{bad'),
    upstream: { mode: 'none' },
    oracle: err,
    expected: err,
  })
}

// 15. Chat upstream 429 structured
{
  const upstreamBody = json({ error: { message: 'mock upstream error', type: 'upstream_error' } })
  const headers = {
    'retry-after': '7',
    'x-ratelimit-remaining': '0',
    'x-github-request-id': 'mock-request-id-0001',
    'x-request-id': 'mock-correlation-0001',
  }
  const expected = openaiError(429, { message: 'mock upstream error', type: 'upstream_error' }, { headers })
  write('chat-upstream-429-structured', {
    request: req('POST', '/chat/completions', basicChat()),
    upstream: { mode: 'response', status: 429, contentType: 'application/json', headers, body: upstreamBody },
    oracle: expected,
    expected,
  })
}

// 16. Chat upstream 400 plain text
{
  const expected = openaiError(400, { message: 'bad stuff', type: 'upstream_error' })
  write('chat-upstream-400-plain', {
    request: req('POST', '/chat/completions', basicChat()),
    upstream: { mode: 'response', status: 400, contentType: 'text/plain', headers: {}, body: '  bad stuff  ' },
    oracle: expected,
    expected,
  })
}

// 17. Chat upstream 401 non-structured JSON
{
  const expected = openaiError(401, { message: '{"message":"nope"}', type: 'upstream_error' })
  write('chat-upstream-401-message-body', {
    request: req('POST', '/chat/completions', basicChat()),
    upstream: { mode: 'response', status: 401, contentType: 'application/json', headers: {}, body: '{"message":"nope"}' },
    oracle: expected,
    expected,
  })
}

// 18. Chat timeout
{
  const expected = openaiError(504, {
    message: 'Upstream request timed out before a response was received.',
    type: 'timeout_error',
  })
  write('chat-timeout', {
    request: req('POST', '/chat/completions', basicChat()),
    upstream: { mode: 'timeout' },
    oracle: expected,
    expected,
  })
}

// 19. Chat connection refused
{
  const oracle = openaiError(500, { message: 'fetch failed', type: 'error' }, {
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  const expected = openaiError(500, { message: '', type: 'error' }, {
    deltas: [{ id: 'runtime-error-message', patch: [] }],
  })
  write('chat-refused', {
    request: req('POST', '/chat/completions', basicChat()),
    upstream: { mode: 'refused' },
    oracle,
    expected,
  })
}

// 20. Unknown path OpenAI dialect
{
  const expected = openaiError(404, { message: 'Unknown endpoint. Check the request path.', type: 'not_found_error' })
  write('unknown-route-v1-nope', {
    request: req('GET', '/v1/nope', null, {}),
    upstream: { mode: 'none' },
    oracle: expected,
    expected,
  })
}

// 21. Unknown Messages root path uses OpenAI dialect
{
  const expected = openaiError(404, { message: 'Unknown endpoint. Check the request path.', type: 'not_found_error' })
  write('unknown-route-messages-root', {
    request: req('GET', '/messages', null, {}),
    upstream: { mode: 'none' },
    oracle: expected,
    expected,
  })
}

// 22. GET /v1/messages -> Anthropic dialect 404
{
  const expected = anthropicError(404, { message: 'Unknown endpoint. Check the request path.', type: 'not_found_error' })
  write('unknown-route-get-v1-messages', {
    request: req('GET', '/v1/messages', null, {}),
    upstream: { mode: 'none' },
    oracle: expected,
    expected,
  })
}

// 23. PUT /v1/messages -> 404 Anthropic dialect
{
  const expected = anthropicError(404, { message: 'Unknown endpoint. Check the request path.', type: 'not_found_error' })
  write('wrong-method-put-v1-messages', {
    request: req('PUT', '/v1/messages', basicMessages()),
    upstream: { mode: 'none' },
    oracle: expected,
    expected,
  })
}

// 24. Chat response without choices -> 500 (ghc-proxy answers 200 empty)
{
  const upstreamBody = json({ id: 'x' })
  const expected = openaiError(500, { message: '', type: 'error' }, {
    deltas: [{ id: 'chat-response-no-choices', patch: [] }, { id: 'runtime-error-message', patch: [] }],
  })
  const oracle = response(200, '', { contentType: 'text/event-stream', headers: { 'cache-control': 'no-cache' } })
  write('chat-response-no-choices', {
    request: req('POST', '/chat/completions', basicChat()),
    upstream: { mode: 'response', status: 200, contentType: 'application/json', headers: {}, body: upstreamBody },
    oracle,
    expected,
  })
}

// 25. Messages wrong content type -> 400 validation detail
{
  const body = basicMessages()
  const detail = {
    path: [],
    message: 'Invalid input: expected object, received string',
    code: 'invalid_type',
    expected: 'object',
  }
  const err = anthropicError(400, {
    message: 'Invalid request payload',
    type: 'invalid_request_error',
    param: 'anthropic.messages',
    details: [detail],
  })
  write('messages-wrong-content-type', {
    request: req('POST', '/v1/messages', body, { 'content-type': 'text/plain' }),
    upstream: { mode: 'none' },
    oracle: err,
    expected: err,
  })
}

console.log('wrote fixtures')
