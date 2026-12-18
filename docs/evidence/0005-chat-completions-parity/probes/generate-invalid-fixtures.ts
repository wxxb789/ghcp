// Invalid-request fixture oracle generator for Goal 0005 (ghc-proxy a2ace26, Bun 1.4.5).
// Usage: bun run generate-invalid-fixtures.ts Q:/repos/ghc-proxy Q:/repos/ghcp-wt/g0005
import fs from 'node:fs'
import path from 'node:path'

const root = process.argv[2] ?? 'Q:/repos/ghc-proxy'
const repo = process.argv[3] ?? 'Q:/repos/ghcp-wt/g0005'
const { parseOpenAIChatPayload } = await import(root + '/src/ingest/validation/openai-chat.ts')
const { normalizeChatRequestContext } = await import(root + '/src/core/capi/index.ts')
const { OpenAIChatAdapter } = await import(root + '/src/adapters/openai-chat-adapter.ts')
const { createServer } = await import(root + '/src/server.ts')
const server = createServer({ logRequests: false })
const app = server.app ?? server

const u = c => ({ role: 'user', content: c })
const base = () => ({ model: 'm', messages: [u('x')] })
const withField = (name, value) => ({ ...base(), [name]: value })

const validationCases = []
const add = (name, body) => validationCases.push({ name, body })

add('root-array', [])
add('root-string', 'x')
add('root-number', 1)
add('root-null', null)
add('root-bool', true)
add('model-missing', { messages: [u('x')] })
add('model-number', { model: 1, messages: [u('x')] })
add('model-empty', { model: '', messages: [u('x')] })
add('messages-missing', { model: 'm' })
add('messages-string', { model: 'm', messages: 'x' })
add('messages-empty', { model: 'm', messages: [] })
add('temperature-low', withField('temperature', -0.1))
add('temperature-high', withField('temperature', 2.1))
add('temperature-string', withField('temperature', 'x'))
add('top-p-low', withField('top_p', -0.1))
add('top-p-high', withField('top_p', 1.1))
add('top-p-string', withField('top_p', 'x'))
add('max-tokens-neg', withField('max_tokens', -1))
add('max-tokens-float', withField('max_tokens', 1.5))
add('max-tokens-string', withField('max_tokens', 'x'))
add('max-tokens-2p53', withField('max_tokens', 9007199254740992))
add('max-tokens-1e20', withField('max_tokens', 1e20))
add('stop-number', withField('stop', 1))
add('stop-array-number', withField('stop', [1]))
add('n-zero', withField('n', 0))
add('n-neg', withField('n', -1))
add('n-float', withField('n', 1.5))
add('n-string', withField('n', 'x'))
add('n-2p53', withField('n', 9007199254740992))
add('stream-string', withField('stream', 'x'))
add('freq-low', withField('frequency_penalty', -2.1))
add('freq-high', withField('frequency_penalty', 2.1))
add('freq-string', withField('frequency_penalty', 'x'))
add('presence-high', withField('presence_penalty', 2.1))
add('logit-bias-string', withField('logit_bias', 'x'))
add('logit-bias-key', withField('logit_bias', { a: 1 }))
add('logit-bias-value-low', withField('logit_bias', { '1': -101 }))
add('logit-bias-value-high', withField('logit_bias', { '1': 101 }))
add('logit-bias-value-string', withField('logit_bias', { '1': 'x' }))
add('logprobs-string', withField('logprobs', 'x'))
add('response-format-string', withField('response_format', 'x'))
add('response-format-text', withField('response_format', { type: 'text' }))
add('response-format-missing-type', withField('response_format', {}))
add('response-format-json-schema', withField('response_format', { type: 'json_schema' }))
add('seed-float', withField('seed', 1.5))
add('seed-string', withField('seed', 'x'))
add('seed-2p53', withField('seed', 9007199254740992))
add('tools-string', withField('tools', 'x'))
add('tools-object', withField('tools', {}))
add('tool-bad-type', withField('tools', [{ type: 'other', function: { name: 'f', parameters: {} } }]))
add('tool-missing-fn', withField('tools', [{ type: 'function' }]))
add('tool-fn-string', withField('tools', [{ type: 'function', function: 'x' }]))
add('tool-name-empty', withField('tools', [{ type: 'function', function: { name: '', parameters: {} } }]))
add('tool-name-missing', withField('tools', [{ type: 'function', function: { parameters: {} } }]))
add('tool-desc-number', withField('tools', [{ type: 'function', function: { name: 'f', description: 1, parameters: {} } }]))
add('tool-params-missing', withField('tools', [{ type: 'function', function: { name: 'f' } }]))
add('tool-params-string', withField('tools', [{ type: 'function', function: { name: 'f', parameters: 'x' } }]))
add('tool-params-type-string', withField('tools', [{ type: 'function', function: { name: 'f', parameters: { type: 'string' } } }]))
add('tool-choice-bad', withField('tool_choice', 'weird'))
add('tool-choice-number', withField('tool_choice', 1))
add('tool-choice-object-bad-type', withField('tool_choice', { type: 'other', function: { name: 'f' } }))
add('tool-choice-object-missing-fn', withField('tool_choice', { type: 'function' }))
add('tool-choice-name-empty', withField('tool_choice', { type: 'function', function: { name: '' } }))
add('tool-choice-undeclared', withField('tool_choice', { type: 'function', function: { name: 'f' } }))
add('user-number', withField('user', 1))
add('reasoning-bad', withField('reasoning_effort', 'ultra'))
add('reasoning-number', withField('reasoning_effort', 1))
add('thinking-zero', withField('thinking_budget', 0))
add('thinking-neg', withField('thinking_budget', -1))
add('thinking-float', withField('thinking_budget', 1.5))
add('thinking-2p53', withField('thinking_budget', 9007199254740992))
add('thinking-string', withField('thinking_budget', 'x'))
add('top-k-null', withField('top_k', null))
add('top-k-plus-temp', { ...base(), temperature: 3, top_k: 1 })
add('top-k-plus-model-empty', { ...base(), model: '', top_k: 1 })
add('top-k-plus-model-number', { ...base(), model: 1, top_k: 1 })
add('top-k-plus-tool-choice', { ...base(), top_k: 1, tool_choice: { type: 'function', function: { name: 'f' } } })
add('msg-role-missing', { model: 'm', messages: [{ content: 'x' }] })
add('msg-role-bad', { model: 'm', messages: [{ role: 'weird', content: 'x' }] })
add('msg-content-missing', { model: 'm', messages: [{ role: 'user' }] })
add('msg-content-empty-obj', { model: 'm', messages: [{ role: 'user', content: {} }] })
add('msg-content-number', { model: 'm', messages: [{ role: 'user', content: 1 }] })
add('msg-content-array-string', { model: 'm', messages: [{ role: 'user', content: ['x'] }] })
add('msg-content-part-object-empty', { model: 'm', messages: [{ role: 'user', content: [{}] }] })
add('msg-content-text-part-missing-text', { model: 'm', messages: [{ role: 'user', content: [{ type: 'text' }] }] })
add('msg-content-image-missing-url', { model: 'm', messages: [{ role: 'user', content: [{ type: 'image_url', image_url: {} }] }] })
add('msg-content-image-detail-bad', { model: 'm', messages: [{ role: 'user', content: [{ type: 'image_url', image_url: { url: 'u', detail: 'max' } }] }] })
add('msg-content-image-detail-number', { model: 'm', messages: [{ role: 'user', content: [{ type: 'image_url', image_url: { url: 'u', detail: 1 } }] }] })
add('msg-content-input-audio', { model: 'm', messages: [u([{ type: 'input_audio', input_audio: { data: 'x', format: 'wav' } }])] })
add('msg-name-number', { model: 'm', messages: [{ role: 'user', name: 1, content: 'x' }] })
add('msg-tool-calls-string', { model: 'm', messages: [{ role: 'assistant', content: 'x', tool_calls: 'x' }] })
add('msg-tool-call-missing-id', { model: 'm', messages: [{ role: 'assistant', content: 'x', tool_calls: [{ type: 'function', function: { name: 'f', arguments: '{}' } }] }] })
add('msg-tool-call-bad-type', { model: 'm', messages: [{ role: 'assistant', content: 'x', tool_calls: [{ id: 'a', type: 'x', function: { name: 'f', arguments: '{}' } }] }] })
add('msg-tool-call-missing-fn', { model: 'm', messages: [{ role: 'assistant', content: 'x', tool_calls: [{ id: 'a', type: 'function' }] }] })
add('msg-tool-call-name-empty', { model: 'm', messages: [{ role: 'assistant', content: 'x', tool_calls: [{ id: 'a', type: 'function', function: { name: '', arguments: '{}' } }] }] })
add('msg-tool-call-args-number', { model: 'm', messages: [{ role: 'assistant', content: 'x', tool_calls: [{ id: 'a', type: 'function', function: { name: 'f', arguments: 1 } }] }] })
add('msg-tool-call-id-number', { model: 'm', messages: [{ role: 'assistant', content: 'x', tool_calls: [{ id: 1, type: 'function', function: { name: 'f', arguments: '{}' } }] }] })
add('msg-tool-no-id', { model: 'm', messages: [{ role: 'tool', content: 'x' }] })
add('msg-tool-empty-id', { model: 'm', messages: [{ role: 'tool', tool_call_id: '', content: 'x' }] })
add('msg-tool-id-number', { model: 'm', messages: [{ role: 'tool', tool_call_id: 1, content: 'x' }] })
add('msg-tool-calls-user', { model: 'm', messages: [{ role: 'user', content: 'x', tool_calls: [] }] })
add('msg-tool-calls-system', { model: 'm', messages: [{ role: 'system', content: 'x', tool_calls: [] }] })
add('msg-tool-calls-null-user', { model: 'm', messages: [{ role: 'user', content: 'x', tool_calls: null }] })
add('msg-tool-calls-absent-name', { model: 'm', messages: [{ role: 'assistant', content: 'x', tool_call_id: 1 }] })
add('msg-many-issues', { model: '', messages: [{ role: 'user', content: 1 }, { role: 'tool', content: 'x' }], temperature: 3, top_k: 1 })
add('many-issues-over-200', { model: 'm', messages: Array.from({ length: 60 }, () => ({ role: 'user', content: { a: 1 }, name: 1 })) })
add('tool-choice-undeclared-plus-ok-tools', { ...base(), tools: [{ type: 'function', function: { name: 'f', parameters: {} } }], tool_choice: { type: 'function', function: { name: 'zz' } } })
add('tool-choice-name-empty-undeclared', withField('tool_choice', { type: 'function', function: { name: '' } }))
add('tool-choice-name-empty-declared', { ...base(), tools: [{ type: 'function', function: { name: 'f', parameters: {} } }], tool_choice: { type: 'function', function: { name: '' } } })

// ghcp validation deltas
const deltaCases = []
const addDelta = (name, body, expectedBody, deltaId) => deltaCases.push({ name, body, expectedBody, deltaId })
const validationError = (details, message = 'Invalid input') => ({
  error: {
    message: 'Invalid request payload',
    type: 'invalid_request_error',
    param: 'openai.chat',
    details: details.map(([p, code, custom]) => ({ path: p, message: custom ?? message, code })),
  },
})
const badRequest = { error: { message: 'Bad Request', type: 'invalid_request_error' } }

addDelta('mct-string', { ...base(), max_completion_tokens: 'x' }, validationError([[['max_completion_tokens'], 'invalid_type']]), 'chat-validation-current-fields')
addDelta('mct-negative', { ...base(), max_completion_tokens: -1 }, validationError([[['max_completion_tokens'], 'too_small']]), 'chat-validation-current-fields')
addDelta('mct-float', { ...base(), max_completion_tokens: 1.5 }, validationError([[['max_completion_tokens'], 'invalid_type']]), 'chat-validation-current-fields')
addDelta('mct-2p53', { ...base(), max_completion_tokens: 9007199254740992 }, validationError([[['max_completion_tokens'], 'too_big']]), 'chat-validation-current-fields')
addDelta('mct-type-object', { ...base(), max_completion_tokens: {} }, validationError([[['max_completion_tokens'], 'invalid_type']]), 'chat-validation-current-fields')

addDelta('legacy-orphan-function', { model: 'm', messages: [{ role: 'function', name: 'f', content: 'x' }] },
  validationError([[[ 'messages', 0 ], 'custom', 'function messages require a preceding assistant function_call']]), 'legacy-upgrade')
addDelta('legacy-function-no-name', { model: 'm', messages: [u('x'), { role: 'function', content: 'x' }] },
  validationError([[[ 'messages', 1, 'name' ], 'invalid_type']]), 'legacy-upgrade')
addDelta('legacy-function-empty-name', { model: 'm', messages: [{ role: 'function', name: '', content: 'x' }] },
  validationError([[[ 'messages', 0, 'name' ], 'too_small'], [[ 'messages', 0 ], 'custom', 'function messages require a preceding assistant function_call']]), 'legacy-upgrade')
addDelta('legacy-assistant-fc-name-empty', { model: 'm', messages: [{ role: 'assistant', content: null, function_call: { name: '', arguments: '{}' } }] },
  validationError([[[ 'messages', 0, 'function_call', 'name' ], 'too_small']]), 'legacy-upgrade')
addDelta('legacy-assistant-fc-name-missing', { model: 'm', messages: [{ role: 'assistant', content: null, function_call: { arguments: '{}' } }] },
  validationError([[[ 'messages', 0, 'function_call', 'name' ], 'invalid_type']]), 'legacy-upgrade')
addDelta('legacy-assistant-fc-args-number', { model: 'm', messages: [{ role: 'assistant', content: null, function_call: { name: 'f', arguments: 1 } }] },
  validationError([[[ 'messages', 0, 'function_call', 'arguments' ], 'invalid_type']]), 'legacy-upgrade')
addDelta('legacy-assistant-fc-string', { model: 'm', messages: [{ role: 'assistant', content: null, function_call: 'auto' }] },
  validationError([[[ 'messages', 0, 'function_call' ], 'invalid_type']]), 'legacy-upgrade')
addDelta('legacy-functions-string', { ...base(), functions: 'x' },
  validationError([[['functions'], 'invalid_type']]), 'legacy-upgrade')
addDelta('legacy-functions-name-empty', { ...base(), functions: [{ name: '' }] },
  validationError([[['functions', 0, 'name'], 'too_small']]), 'legacy-upgrade')
addDelta('legacy-functions-params-string', { ...base(), functions: [{ name: 'f', parameters: 'x' }] },
  validationError([[['functions', 0, 'parameters'], 'invalid_type']]), 'legacy-upgrade')
addDelta('legacy-functions-params-type-string', { ...base(), functions: [{ name: 'f', parameters: { type: 'string' } }] },
  validationError([[['functions', 0, 'parameters'], 'custom', 'tool function.parameters must describe an object']]), 'legacy-upgrade')
addDelta('legacy-function-call-type-number', { ...base(), function_call: 5 },
  validationError([[['function_call'], 'invalid_type']]), 'legacy-upgrade')
addDelta('legacy-function-call-bad-string', { ...base(), function_call: 'required' },
  validationError([[['function_call'], 'invalid_value']]), 'legacy-upgrade')
addDelta('legacy-function-call-name-empty', { ...base(), function_call: { name: '' } },
  validationError([[['function_call', 'name'], 'too_small'], [['function_call', 'name'], 'custom', 'function_call.name must reference a declared function']]), 'legacy-upgrade')
addDelta('legacy-function-call-name-missing', { ...base(), function_call: {} },
  validationError([[['function_call', 'name'], 'invalid_type']]), 'legacy-upgrade')
addDelta('legacy-function-call-undeclared', { ...base(), function_call: { name: 'f' } },
  validationError([[['function_call', 'name'], 'custom', 'function_call.name must reference a declared function']]), 'legacy-upgrade')
addDelta('legacy-function-call-undeclared-with-functions', { ...base(), functions: [{ name: 'g' }], function_call: { name: 'f' } },
  validationError([[['function_call', 'name'], 'custom', 'function_call.name must reference a declared function']]), 'legacy-upgrade')
addDelta('legacy-function-call-declared-with-tools', { ...base(), tools: [{ type: 'function', function: { name: 'f', parameters: {} } }], functions: [{ name: 'g' }], function_call: { name: 'g' } },
  validationError([[['function_call', 'name'], 'custom', 'function_call.name must reference a declared function']]), 'legacy-upgrade')
addDelta('tool-choice-only-in-functions-with-tools', { ...base(), tools: [{ type: 'function', function: { name: 'cur', parameters: {} } }], functions: [{ name: 'legacy' }], tool_choice: { type: 'function', function: { name: 'legacy' } } },
  validationError([[['tool_choice', 'function', 'name'], 'custom', 'tool_choice.function.name must reference a declared tool']]), null)
addDelta('tool-choice-undeclared-with-tools-and-functions', { ...base(), tools: [{ type: 'function', function: { name: 'cur', parameters: {} } }], functions: [{ name: 'legacy' }], tool_choice: { type: 'function', function: { name: 'missing' } } },
  validationError([[['tool_choice', 'function', 'name'], 'custom', 'tool_choice.function.name must reference a declared tool']]), null)
addDelta('functions-tool-choice-undeclared', { ...base(), functions: [{ name: 'legacy' }], tool_choice: { type: 'function', function: { name: 'missing' } } },
  validationError([[['tool_choice', 'function', 'name'], 'custom', 'tool_choice.function.name must reference a declared tool']]), null)

// Fixed messages / raw cases
const rawCases = []
const addRaw = (name, raw, kind, expectedBody, deltaId) => rawCases.push({ name, raw, kind, expectedBody, deltaId })
addRaw('malformed-not-json', 'not json', 'bad-request', badRequest)
addRaw('malformed-empty', '', 'bad-request', badRequest)
addRaw('malformed-trailing', '{"model":"m","messages":[{"role":"user","content":"x"}]} xx', 'bad-request', badRequest)
addRaw('malformed-comment', '/*c*/{"model":"m","messages":[{"role":"user","content":"x"}]}', 'bad-request', badRequest)
addRaw('duplicate-top-level', '{"model":"","model":"m","messages":[{"role":"user","content":"x"}]}', 'bad-request', badRequest, 'chat-duplicate-keys')
addRaw('duplicate-message', '{"model":"m","messages":[{"role":"user","content":"x","role":"assistant"}]}', 'bad-request', badRequest, 'chat-duplicate-keys')
addRaw('ct-form', JSON.stringify(base()), 'content-type', validationError([[[], 'invalid_type']]), 'chat-content-type')

const contentTypes = {
  'ct-form': 'application/x-www-form-urlencoded',
}

const outDir = path.join(repo, 'tests', 'Ghcp.CodecTests', 'Fixtures', 'OpenAiChatProtocol', 'invalid')
fs.mkdirSync(outDir, { recursive: true })

let failures = 0
let count = 0
const pointer = key => key.replaceAll('~', '~0').replaceAll('/', '~1')
function diff(before, after, at = '') {
  if (JSON.stringify(before) === JSON.stringify(after)) return []
  if (before && after && typeof before === 'object' && typeof after === 'object' && !Array.isArray(before) && !Array.isArray(after)) {
    return [
      ...Object.keys(before).filter(key => !Object.hasOwn(after, key)).map(key => ({ op: 'remove', path: `${at}/${pointer(key)}` })),
      ...Object.keys(after).flatMap(key => {
        const child = `${at}/${pointer(key)}`
        return Object.hasOwn(before, key) ? diff(before[key], after[key], child) : [{ op: 'add', path: child, value: after[key] }]
      }),
    ]
  }
  return [{ op: 'replace', path: at, value: after }]
}

function parseOracle(inputText) {
  let payload
  try {
    payload = parseOpenAIChatPayload(JSON.parse(inputText))
  } catch (error) {
    if (!error?.body || !error?.status) throw error
    return { status: error.status, body: error.body }
  }
  const requestContext = normalizeChatRequestContext(payload, new Headers())
  const { payload: body } = new OpenAIChatAdapter().toCapiPlan(payload, { requestContext })
  return { status: 200, body: JSON.parse(JSON.stringify(body)) }
}

async function httpErrorOracle(inputText, contentType) {
  const response = await app.handle(new Request('http://127.0.0.1:4141/chat/completions', {
    method: 'POST',
    headers: contentType ? { 'content-type': contentType } : {},
    body: new TextEncoder().encode(inputText),
  }))
  if (response.status !== 400) throw new Error(`Expected a local rejection, got ${response.status}`)
  return await response.json()
}

function writeCase(name, inputText, contentType, kind, oracleBody, expectedBody, deltaId, oracleStatus = 400, expectedStatus = 400) {
  const oracleText = JSON.stringify(oracleBody)
  const expectedText = JSON.stringify(expectedBody)
  const deltas = deltaId ? [{ id: deltaId, patch: diff(oracleBody, expectedBody) }] : []
  const meta = {
    contentType: contentType ?? null,
    kind,
    oracleStatus,
    expectedStatus,
    sources: [
      'src/ingest/validation/openai-chat.ts:16-146',
      'src/ingest/validation/shared.ts:122-229',
      'src/server.ts:129-212',
    ],
    deltas,
  }
  fs.writeFileSync(path.join(outDir, `${name}.in.json`), inputText)
  fs.writeFileSync(path.join(outDir, `${name}.oracle.json`), oracleText + '\n')
  fs.writeFileSync(path.join(outDir, `${name}.error.json`), expectedText + '\n')
  fs.writeFileSync(path.join(outDir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
  count++
}

for (const c of validationCases) {
  const inputText = JSON.stringify(c.body)
  try {
    const parsed = parseOpenAIChatPayload(structuredClone(c.body))
    console.error('ORACLE ACCEPTED', c.name, JSON.stringify(parsed).slice(0, 120))
    failures++
  } catch (error) {
    const body = error?.body
    if (!body) {
      console.error('NO ORACLE BODY', c.name, error?.status, error?.message)
      failures++
      continue
    }
    writeCase(c.name, inputText, 'application/json', 'validation', body, body, null)
  }
}

for (const c of deltaCases) {
  const inputText = JSON.stringify(c.body)
  const oracle = parseOracle(inputText)
  writeCase(c.name, inputText, 'application/json', 'validation', oracle.body, c.expectedBody, c.deltaId, oracle.status)
}

for (const c of rawCases) {
  const contentType = contentTypes[c.name] ?? 'application/json'
  const oracle = c.deltaId === 'chat-duplicate-keys'
    ? parseOracle(c.raw)
    : { status: 400, body: await httpErrorOracle(c.raw, contentType) }
  writeCase(c.name, c.raw, contentType, c.kind, oracle.body, c.expectedBody, c.deltaId, oracle.status)
}

// Content-Type fixtures (valid JSON body, invalid/parity responses)
const ctBase = JSON.stringify(base())
writeCase('ct-missing', ctBase, null, 'validation', await httpErrorOracle(ctBase, null), {
  error: { message: 'Invalid request payload', type: 'invalid_request_error', param: 'openai.chat', details: [
    { path: [], message: 'Invalid input: expected object, received undefined', code: 'invalid_type', expected: 'object' },
  ] },
}, null)
writeCase('ct-text', ctBase, 'text/plain', 'validation', await httpErrorOracle(ctBase, 'text/plain'), {
  error: { message: 'Invalid request payload', type: 'invalid_request_error', param: 'openai.chat', details: [
    { path: [], message: 'Invalid input: expected object, received string', code: 'invalid_type', expected: 'object' },
  ] },
}, null)
writeCase('ct-text-malformed', 'not json', 'text/plain', 'validation', await httpErrorOracle('not json', 'text/plain'), {
  error: { message: 'Invalid request payload', type: 'invalid_request_error', param: 'openai.chat', details: [
    { path: [], message: 'Invalid input: expected object, received string', code: 'invalid_type', expected: 'object' },
  ] },
}, null)
writeCase('ct-missing-malformed', 'not json', null, 'validation', await httpErrorOracle('not json', null), {
  error: { message: 'Invalid request payload', type: 'invalid_request_error', param: 'openai.chat', details: [
    { path: [], message: 'Invalid input: expected object, received undefined', code: 'invalid_type', expected: 'object' },
  ] },
}, null)
const titleCaseInput = '{"model":"","messages":[{"role":"user","content":"x"}]}'
writeCase('ct-titlecase-invalid', titleCaseInput, 'Application/JSON', 'validation', await httpErrorOracle(titleCaseInput, 'Application/JSON'),
  validationError([[['model'], 'too_small']]), 'chat-content-type')

console.log(`generated ${count} invalid fixtures, failures=${failures}`)
process.exit(failures === 0 ? 0 : 1)
