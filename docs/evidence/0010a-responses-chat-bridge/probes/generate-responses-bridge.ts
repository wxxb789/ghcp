import { readFileSync, rmSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { hostFixtures, oracle, requestFixtures } from './oracle-run'
import {
  catalog, clientRequest, grokModel, jsonType, lowMediumModel, mainModel, messagesOnlyModel,
  model, noEffortModel, noParallelModel, noStreamModel, noToolsModel, noStructuredModel,
  noVisionModel, responsesOnlyModel, serverHarness, setConfig, sseType,
} from './reference-server'
import type { ModelFixture } from './reference-server'
import { assistant, buildCases, call, customTool, fnTool, output, r2Names, r3Names, user, validatorFirst } from './bridge-request-cases'

const run = oracle(import.meta.url)
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const { APPLY_PATCH_LARK_GRAMMAR } = await import(run.ghcProxy('src/translator/responses/apply-patch-grammar.ts'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))
const fallbackConfig = { responsesChatCompletionsFallback: true, useFunctionApplyPatch: true }
const cases = buildCases(APPLY_PATCH_LARK_GRAMMAR)

const dir = requestFixtures
rmSync(resolve(run.output, dir), { recursive: true, force: true })
rmSync(resolve(run.output, hostFixtures), { recursive: true, force: true })
const responsesOnly = responsesOnlyModel
const messagesOnly = messagesOnlyModel

const normalizedChat = (body: Record<string, unknown>) => {
  const copy = structuredClone(body)
  if (Object.hasOwn(copy, 'max_tokens')) {
    copy.max_completion_tokens = copy.max_tokens
    delete copy.max_tokens
  }
  return copy
}

let currentConfig = ''
for (const entry of cases) {
  const config = entry.config ?? fallbackConfig
  const configKey = JSON.stringify(config)
  if (configKey !== currentConfig) {
    await setConfig(run, config)
    currentConfig = configKey
  }
  const headers = { 'content-type': 'application/json', ...(entry.headers ?? {}) }
  const outcome = await exchange(entry.payload, { headers })
  const path = `${dir}/${entry.name}`
  run.json(`${path}.in.json`, entry.payload)
  const dispatch = outcome.dispatches[0]
  const body = dispatch ? null : JSON.parse(outcome.body || '{}')
  const referenceValidator = !validatorFirst.has(entry.name)
    && outcome.status === 400 && body?.error?.type === 'invalid_request_error'
    && !entry.name.startsWith('store-')
  const isValidator = validatorFirst.has(entry.name) || referenceValidator
  const expectation = entry.expectation
  const meta: Record<string, unknown> = {
    matrixRow: { table: r3Names.has(entry.name) ? 'R3' : r2Names.has(entry.name) ? 'R2' : 'R1', row: entry.name },
    catalog,
    inboundHeaders: headers,
    oracleStatus: outcome.status,
    expectedStatus: outcome.status,
    upstreamCalls: outcome.dispatches.length,
  }
  if (isValidator) meta.validatorFirst = true
  if (entry.config) meta.useFunctionApplyPatch = config.useFunctionApplyPatch !== false
  const payloadTools = Array.isArray(entry.payload.tools) ? entry.payload.tools : []
  const strictOmitted = payloadTools.filter(tool => tool && typeof tool === 'object'
    && (tool as Record<string, unknown>).type === 'function'
    && (tool as Record<string, unknown>).strict === undefined).length
  const autoEffects: Record<string, number> = {}
  if (dispatch && strictOmitted > 0) autoEffects.lossy_function_tool_strict_omitted = strictOmitted
  const effects = { ...autoEffects, ...(expectation?.effects ?? {}) }
  if (Object.keys(effects).length > 0) run.json(`${path}.effects.json`, effects)
  if (dispatch) {
    if (dispatch.path !== '/chat/completions') throw new Error(`${entry.name}: dispatched ${dispatch.path}`)
    const fixtureHeaders = { ...dispatch.headers }
    if (Object.hasOwn(fixtureHeaders, 'x-interaction-id')) fixtureHeaders['x-interaction-id'] = 'trace-fixture-1'
    meta.upstreamHeaders = fixtureHeaders
    run.json(`${path}.oracle.json`, JSON.parse(dispatch.body))
    run.json(`${path}.out.chat.json`, normalizedChat(JSON.parse(dispatch.body)))
  } else {
    run.json(`${path}.oracle.json`, { status: outcome.status, body })
    const error = body?.error ?? {}
    run.json(`${path}.error.json`, {
      status: outcome.status,
      type: error.type ?? null,
      code: error.code ?? null,
      param: error.param ?? null,
      message: error.message ?? null,
    })
  }
  run.json(`${path}.meta.json`, meta)
}

// ---- Response direction: one finite Chat result per case ------------------------------

const responseDir = `${dir}/response`
const streamDir = `${dir}/stream`
const chatResult = (
  message: Record<string, unknown>,
  over: Record<string, unknown> = {},
) => ({
  id: 'chatcmpl-fixture',
  object: 'chat.completion',
  created: 1700000000,
  model: mainModel,
  choices: [{ index: 0, message: { role: 'assistant', ...message }, finish_reason: 'stop' }],
  usage: { prompt_tokens: 10, completion_tokens: 5, total_tokens: 15 },
  ...over,
})

const respRequest = (over: Record<string, unknown> = {}) => ({
  model: mainModel, store: false, input: [user('hello')], stream: false, max_output_tokens: 256, ...over,
})

interface ResponseCase {
  name: string
  body?: unknown
  rawBody?: string
  request?: Record<string, unknown>
  effects?: string[]
  correction?: string
}

const toolLookup = { tools: [fnTool('lookup')] }
const toolCustom = { tools: [customTool('write_note')] }
const toolParallel = { tools: [fnTool('lookup'), fnTool('other')] }

const responseCases: ResponseCase[] = [
  { name: 'text', body: chatResult({ content: 'Hello.' }) },
  { name: 'text-and-refusal', body: chatResult({ content: [{ type: 'text', text: 'A' }, { type: 'refusal', refusal: 'B' }] }) },
  { name: 'refusal-only', body: chatResult({ content: [{ type: 'refusal', refusal: 'No.' }] }) },
  { name: 'empty-content', body: chatResult({ content: null }) },
  { name: 'message-phase', body: chatResult({ phase: 'commentary', content: 'Narrate.' }) },
  { name: 'reasoning-omitted', body: chatResult({ reasoning_content: 'thinking', content: 'Hello.' }), effects: ['lossy_reasoning_omitted'] },
  {
    name: 'tool-call-function',
    request: respRequest(toolLookup),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-custom',
    request: respRequest(toolCustom),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":"note text"}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":"note text"}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-custom-invalid-wrapper',
    request: respRequest(toolCustom),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":5}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":5}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-function-invalid-arguments',
    request: respRequest(toolLookup),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{bad' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{bad' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-parallel',
    request: respRequest(toolParallel),
    body: chatResult({
      content: null,
      tool_calls: [
        { index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"a"}' } },
        { index: 1, id: 'call_2', type: 'function', function: { name: 'other', arguments: '{"query":"b"}' } },
      ],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [
      { id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"a"}' } },
      { id: 'call_2', type: 'function', function: { name: 'other', arguments: '{"query":"b"}' } },
    ] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-namespace-reverse-map',
    request: respRequest({ tools: [fnTool('lookup', { namespace: 'files' })] }),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'files__lookup', arguments: '{}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'files__lookup', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-historical-only-unknown',
    request: respRequest({ input: [call('call_hist', 'history_tool', '{}'), output('call_hist', 'ok'), user('now')] }),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_2', type: 'function', function: { name: 'history_tool', arguments: '{}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_2', type: 'function', function: { name: 'history_tool', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  { name: 'finish-stop', body: chatResult({ content: 'Done.' }) },
  { name: 'finish-tool-calls', body: chatResult({ content: 'Done.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Done.' }, finish_reason: 'tool_calls' }] }) },
  { name: 'finish-length-incomplete', body: chatResult({ content: 'Cut.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Cut.' }, finish_reason: 'length' }] }) },
  { name: 'finish-content-filter-incomplete', body: chatResult({ content: 'Cut.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Cut.' }, finish_reason: 'content_filter' }] }) },
  { name: 'finish-error-502', body: chatResult({ content: 'Bad.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Bad.' }, finish_reason: 'error' }] }) },
  { name: 'finish-unknown-502', body: chatResult({ content: 'Bad.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Bad.' }, finish_reason: 'weird' }] }) },
  { name: 'tool-choice-required-violation', request: respRequest({ ...toolLookup, tool_choice: 'required' }), body: chatResult({ content: 'No calls.' }) },
  {
    name: 'tool-choice-allowed-violation',
    request: respRequest({ ...toolParallel, tool_choice: { type: 'allowed_tools', mode: 'auto', tools: [{ type: 'function', name: 'lookup' }] } }),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'other', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'other', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
    correction: 'The bridge tool map filters tools excluded by allowed_tools, so an upstream call outside allowed_tools resolves as unknown_upstream_tool before tool_choice validation',
  },
  {
    name: 'tool-choice-none-violation',
    request: respRequest({ ...toolLookup, tool_choice: 'none' }),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'parallel-tool-calls-violation',
    request: respRequest({ ...toolParallel, parallel_tool_calls: false }),
    body: chatResult({ content: null, tool_calls: [
      { id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } },
      { id: 'call_2', type: 'function', function: { name: 'other', arguments: '{}' } },
    ] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [
      { id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } },
      { id: 'call_2', type: 'function', function: { name: 'other', arguments: '{}' } },
    ] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'missing-tool-identity',
    request: respRequest(toolLookup),
    body: chatResult({ content: null, tool_calls: [{ type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, finish_reason: 'stop' }] }),
  },
  { name: 'usage-full', body: chatResult({ content: 'Hello.' }, { usage: { prompt_tokens: 100, completion_tokens: 20, total_tokens: 120, prompt_tokens_details: { cached_tokens: 40 }, completion_tokens_details: { reasoning_tokens: 7 } } }) },
  { name: 'usage-absent', body: (() => { const body = chatResult({ content: 'Hello.' }); delete body.usage; return body })() },
  { name: 'usage-missing-total', body: chatResult({ content: 'Hello.' }, { usage: { prompt_tokens: 10, completion_tokens: 5 } }) },
  { name: 'usage-invalid', body: chatResult({ content: 'Hello.' }, { usage: 'bad' }) },
  { name: 'upstream-error-chunk', body: { type: 'error', error: { message: 'Boom happens' } } },
  { name: 'missing-choices', body: { id: 'chatcmpl-fixture', object: 'chat.completion', created: 1700000000, model: mainModel } },
  { name: 'multiple-choices', body: { ...chatResult({ content: 'A' }), choices: [{ index: 0, message: { role: 'assistant', content: 'A' }, finish_reason: 'stop' }, { index: 1, message: { role: 'assistant', content: 'B' }, finish_reason: 'stop' }] } },
  { name: 'no-message-or-delta', body: { ...chatResult({ content: 'A' }), choices: [{ index: 0, finish_reason: 'stop' }] } },
  { name: 'conflicting-message-and-delta', body: { ...chatResult({ content: 'A' }), choices: [{ index: 0, message: { role: 'assistant', content: 'A' }, delta: { content: 'B' }, finish_reason: 'stop' }] } },
  { name: 'conflicting-phase', body: chatResult({ phase: 'commentary', content: 'Hi.' }), correction: 'conflicting_upstream_phase is unreachable from one non-stream message; the fixture pins single-phase acceptance' },
  {
    name: 'envelope-echo',
    request: respRequest({
      instructions: 'Lead.', metadata: { fixture: 'value' }, user: 'user-fixture', temperature: 0.4, top_p: 0.8,
      parallel_tool_calls: true, truncation: 'disabled', tool_choice: 'auto', tools: [fnTool('lookup'), customTool('write_note')],
    }),
    body: chatResult({ content: 'Echo.' }),
  },
  { name: 'failed-finish-envelope-502-translation-error', body: chatResult({ content: 'Bad.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Bad.' }, finish_reason: 'error' }] }) },
  {
    name: 'apply-patch-reverse-map',
    request: respRequest({ tools: [customTool('apply_patch')] }),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'apply_patch', arguments: '{"input":"*** Begin Patch"}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'apply_patch', arguments: '{"input":"*** Begin Patch"}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'canonical-name-unique-match',
    request: respRequest({ tools: [fnTool('lookup', { namespace: 'files' })] }),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'unknown-tool',
    request: respRequest(toolLookup),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'mystery', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'mystery', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  { name: 'missing-finish-reason', body: { ...chatResult({ content: 'Hi.' }), choices: [{ index: 0, message: { role: 'assistant', content: 'Hi.' } }] } },
  { name: 'invalid-finish-reason', body: { ...chatResult({ content: 'Hi.' }), choices: [{ index: 0, message: { role: 'assistant', content: 'Hi.' }, finish_reason: 5 }] } },
  { name: 'invalid-upstream-content', body: chatResult({ content: 42 }) },
  { name: 'unsupported-upstream-content', body: chatResult({ content: [{ type: 'image_url', image_url: { url: 'https://example.com/a.png' } }] }) },
  { name: 'invalid-upstream-refusal', body: chatResult({ refusal: 5 }) },
  { name: 'invalid-upstream-tool-calls', body: chatResult({ tool_calls: 'bad' }) },
  { name: 'invalid-upstream-tool-call', body: chatResult({ tool_calls: [5] }) },
  { name: 'conflicting-upstream-tool-call', request: respRequest(toolLookup), body: chatResult({ content: null, tool_calls: [
    { index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } },
    { index: 0, id: 'call_2', type: 'function', function: { name: 'lookup', arguments: '{}' } },
  ] }) },
  { name: 'invalid-upstream-message', body: { ...chatResult({ content: 'Hi.' }), choices: [{ index: 0, message: [], finish_reason: 'stop' }] } },
  { name: 'non-object-upstream-json', rawBody: '[]' },
  { name: 'malformed-upstream-json', rawBody: '{not json' },
]

const normalizeIds = (text: string): string => {
  const counters = new Map<string, number>()
  return text.replace(/\b(resp|msg|fc|ctc)_[0-9a-f]{24}\b/g, (_match, prefix: string) => {
    const next = (counters.get(prefix) ?? 0) + 1
    counters.set(prefix, next)
    return `${prefix}_fixture_${next}`
  }).replace(/"created_at":\d+/g, '"created_at":1700000000')
}

const runtimeErrorBody = { error: { message: 'Invalid upstream Chat Completions response.', type: 'error' } }
for (const entry of responseCases) {
  await setConfig(run, fallbackConfig)
  const request = entry.request ?? respRequest()
  const outcome = await exchange(request, {
    upstream: () => entry.rawBody !== undefined
      ? new Response(entry.rawBody, { headers: { 'content-type': 'application/json' } })
      : Response.json(entry.body, { headers: { 'content-type': 'application/json' } }),
  })
  const path = `${responseDir}/${entry.name}`
  run.json(`${path}.upstream.json`, entry.rawBody !== undefined ? { raw: entry.rawBody } : entry.body)
  const parsed = (() => { try { return JSON.parse(outcome.body) } catch { return undefined } })()
  const isMalformed = entry.name === 'malformed-upstream-json'
  const expectedStatus = isMalformed ? 500 : outcome.status
  const expectedBody = isMalformed ? runtimeErrorBody : parsed
  if (outcome.status === 200) {
    const normalized = normalizeIds(outcome.body)
    run.json(`${path}.oracle.json`, JSON.parse(normalized))
    run.json(`${path}.client.json`, JSON.parse(normalized))
  } else if (isMalformed) {
    run.json(`${path}.oracle.json`, { status: outcome.status, body: parsed ?? outcome.body })
    run.json(`${path}.client.json`, expectedBody)
  } else {
    run.json(`${path}.oracle.json`, { status: outcome.status, body: parsed })
    run.json(`${path}.client.json`, expectedBody)
  }
  const meta: Record<string, unknown> = {
    request,
    catalog,
    requestStream: false,
    upstreamStatus: 200,
    oracleStatus: outcome.status,
    expectedStatus,
    upstreamCalls: outcome.dispatches.length,
  }
  if (entry.effects) {
    meta.effects = entry.effects
    run.json(`${path}.effects.json`, entry.effects)
  }
  if (isMalformed) meta.deltas = [{ id: 'runtime-error-message', patch: [] }]
  if (entry.correction) meta.correction = entry.correction
  run.json(`${path}.meta.json`, meta)
}

// ---- Stream direction: one Chat SSE stream per case ------------------------------------

const sse = (chunks: unknown[], done = true) =>
  `${chunks.map(chunk => `data: ${typeof chunk === 'string' ? chunk : JSON.stringify(chunk)}\n\n`).join('')}${done ? 'data: [DONE]\n\n' : ''}`
const chunkObj = (delta: Record<string, unknown>, finish: string | null = null, over: Record<string, unknown> = {}) => ({
  id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel,
  choices: [{ index: 0, delta: { role: 'assistant', ...delta }, finish_reason: finish }],
  ...over,
})
const emptyChoices = (usage: Record<string, unknown>, over: Record<string, unknown> = {}) => ({
  id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel,
  choices: [], usage, ...over,
})
const doneChunk = (finish = 'stop') => ({
  id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel,
  choices: [{ index: 0, delta: {}, finish_reason: finish }],
})

interface StreamCase {
  name: string
  wire: string
  request?: Record<string, unknown>
  effects?: string[]
  correction?: string
}

const twoToolChunks = [
  chunkObj({ tool_calls: [
    { index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":' } },
    { index: 1, id: 'call_2', type: 'function', function: { name: 'other', arguments: '{"query":"b"}' } },
  ] }),
  chunkObj({ tool_calls: [
    { index: 0, function: { arguments: '"a"}' } },
  ] }, 'tool_calls'),
]

const streamCases: StreamCase[] = [
  { name: 'first-chunk-created-in-progress', wire: sse([chunkObj({ content: 'Hello.' }, 'stop')]) },
  { name: 'text-delta', wire: sse([chunkObj({ content: 'Hello.' }), doneChunk()]) },
  { name: 'text-done-only', wire: sse([chunkObj({ content: 'Hello.' }, 'stop')]) },
  { name: 'text-multiple-deltas', wire: sse([chunkObj({ content: 'Hel' }), chunkObj({ content: 'lo.' }), doneChunk()]) },
  { name: 'refusal-delta', wire: sse([chunkObj({ refusal: 'No.' }, 'stop')]) },
  { name: 'phase-commentary', wire: sse([chunkObj({ phase: 'commentary' }), chunkObj({ content: 'Narrate.' }, 'stop')]) },
  {
    name: 'tool-function-args-delta-done',
    request: respRequest({ ...toolLookup, stream: true }),
    effects: [],
    wire: sse([chunkObj({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":' } }] }), chunkObj({ tool_calls: [{ index: 0, function: { arguments: '"q"}' } }] }, 'tool_calls')]),
  },
  {
    name: 'tool-custom-input-delta-done',
    request: respRequest({ ...toolCustom, stream: true }),
    wire: sse([chunkObj({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":' } }] }), chunkObj({ tool_calls: [{ index: 0, function: { arguments: '"note"}' } }] }, 'tool_calls')]),
  },
  {
    name: 'tool-parallel',
    request: respRequest({ ...toolParallel, stream: true }),
    wire: sse(twoToolChunks),
  },
  { name: 'reasoning-omitted-once', effects: ['lossy_reasoning_omitted'], wire: sse([chunkObj({ reasoning_content: 'think' }), chunkObj({ reasoning_content: 'more' }), chunkObj({ content: 'Hi.' }, 'stop')]) },
  { name: 'usage-only-tail', wire: sse([chunkObj({ content: 'Hi.' }), doneChunk(), emptyChoices({ prompt_tokens: 10, completion_tokens: 5, total_tokens: 15 })]) },
  { name: 'done-terminal', wire: sse([chunkObj({ content: 'Hi.' }), doneChunk()]) },
  { name: 'eof-before-finish', wire: sse([chunkObj({ content: 'Hi.' })], false) },
  { name: 'failed-finish', wire: sse([chunkObj({ content: 'Bad.' }, 'error')]) },
  { name: 'malformed-json-chunk', wire: sse(['{not json']) },
  { name: 'chunk-not-object', wire: sse(['[]']) },
  { name: 'error-frame-sanitized', wire: sse([{ type: 'error', error: { message: 'Bad {frame} [here]' } }]) },
  { name: 'error-frame-clean', wire: sse([{ type: 'error', error: { message: 'Clean upstream failure.' } }]) },
  { name: 'multiple-choices', wire: sse([{ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 0, delta: { content: 'A' } }, { index: 1, delta: { content: 'B' } }] }]) },
  { name: 'missing-choices', wire: sse([{ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel }]) },
  { name: 'index-nonzero', wire: sse([{ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 1, delta: { content: 'A' } }] }]) },
  { name: 'conflicting-mode', wire: sse([chunkObj({ content: 'A' }), { id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 0, message: { role: 'assistant', content: 'B' }, finish_reason: 'stop' }] }]) },
  { name: 'conflicting-finish-reasons', wire: sse([chunkObj({ content: 'A' }, 'stop'), doneChunk('length')]) },
  { name: 'model-drift', wire: sse([chunkObj({ content: 'A' }), { ...chunkObj({ content: 'B' }), model: 'other-model' }]) },
  { name: 'invalid-phase', wire: sse([chunkObj({ phase: 'weird', content: 'A' }, 'stop')]) },
  {
    name: 'invalid-tool-arguments-at-close',
    request: respRequest({ ...toolLookup, stream: true }),
    wire: sse([chunkObj({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{bad' } }] }, 'tool_calls')]),
  },
  {
    name: 'tool-choice-violation-at-close',
    request: respRequest({ ...toolLookup, tool_choice: 'required', stream: true }),
    wire: sse([doneChunk()]),
  },
  {
    name: 'parallel-violation-at-close',
    request: respRequest({ ...toolParallel, parallel_tool_calls: false, stream: true }),
    wire: sse(twoToolChunks),
  },
  {
    name: 'output-char-limit',
    request: { model: mainModel, store: false, input: [user('hello')], stream: true },
    wire: sse([chunkObj({ content: 'x'.repeat(512_001) }, 'stop')]),
  },
  {
    name: 'tool-lane-limit',
    request: respRequest({ ...toolLookup, stream: true }),
    wire: sse([chunkObj({ tool_calls: Array.from({ length: 1025 }, (_, index) => ({ index, id: `call_${index}`, type: 'function', function: { name: 'lookup', arguments: '{}' } })) }, 'tool_calls')]),
  },
  { name: 'sequence-number-monotonic', wire: sse([chunkObj({ content: 'A' }), chunkObj({ content: 'B' }), chunkObj({ content: 'C' }, 'stop')]) },
  { name: 'stream-request-with-message-chunk', wire: sse([chunkObj({ content: 'A' }), { id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 0, message: { role: 'assistant', content: 'B' }, finish_reason: 'stop' }] }]) },
  { name: 'empty-data-chunk', wire: `data: \n\ndata: ${JSON.stringify(chunkObj({ content: 'Hi.' }, 'stop'))}\n\ndata: [DONE]\n\n` },
  { name: 'choices-empty-before-finish', wire: sse([emptyChoices({ prompt_tokens: 10, completion_tokens: 5, total_tokens: 15 }), chunkObj({ content: 'Hi.' }, 'stop')]) },
  { name: 'live-reasoning-issue-once', effects: ['lossy_reasoning_omitted'], wire: sse([chunkObj({ reasoning_content: 'think' }), chunkObj({ reasoning_content: 'more' }), chunkObj({ content: 'Hi.' }, 'stop')]) },
  {
    name: 'tool-lane-buffers-args-until-id-name',
    request: respRequest({ ...toolLookup, stream: true }),
    wire: sse([
      chunkObj({ tool_calls: [{ index: 0, function: { arguments: '{"query":' } }] }),
      chunkObj({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'lookup' } }] }),
      chunkObj({ tool_calls: [{ index: 0, function: { arguments: '"q"}' } }] }, 'tool_calls'),
    ]),
  },
  { name: 'finish-length-incomplete-stream', wire: sse([chunkObj({ content: 'Cut.' }, 'length')]) },
  { name: 'finish-content-filter-incomplete-stream', wire: sse([chunkObj({ content: 'Cut.' }, 'content_filter')]) },
  { name: 'invalid-upstream-delta', wire: sse([{ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 0, delta: [], finish_reason: null }] }]) },
  { name: 'invalid-finish-reason-stream', wire: sse([chunkObj({ content: 'Hi.' }, 5 as unknown as string)]) },
  { name: 'invalid-upstream-content-stream', wire: sse([chunkObj({ content: 42 }, 'stop')]) },
  { name: 'unsupported-upstream-content-stream', wire: sse([chunkObj({ content: [{ type: 'image_url' }] }, 'stop')]) },
  { name: 'invalid-upstream-refusal-stream', wire: sse([chunkObj({ refusal: 5 }, 'stop')]) },
  { name: 'invalid-upstream-tool-calls-stream', wire: sse([chunkObj({ tool_calls: 'bad' }, 'stop')]) },
  { name: 'invalid-upstream-tool-call-stream', wire: sse([chunkObj({ tool_calls: [5] }, 'stop')]) },
  { name: 'conflicting-upstream-tool-call-stream', wire: sse([chunkObj({ tool_calls: [
    { index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } },
    { index: 0, id: 'call_2', type: 'function', function: { name: 'lookup', arguments: '{}' } },
  ] }, 'stop')]) },
]

for (const entry of streamCases) {
  await setConfig(run, fallbackConfig)
  const request = entry.request ?? respRequest({ stream: true })
  const outcome = await exchange(request, {
    upstream: () => new Response(entry.wire, { headers: { 'content-type': sseType } }),
  })
  const path = `${streamDir}/${entry.name}`
  run.write(`${path}.upstream.sse`, entry.wire)
  const oracle = normalizeIds(outcome.body)
  run.write(`${path}.oracle.sse`, oracle)
  run.write(`${path}.client.sse`, oracle)
  const meta: Record<string, unknown> = {
    request,
    catalog,
    requestStream: true,
    upstreamStatus: 200,
    oracleStatus: outcome.status,
    expectedStatus: outcome.status,
    upstreamCalls: outcome.dispatches.length,
  }
  if (entry.effects) meta.effects = entry.effects
  if (entry.correction) meta.correction = entry.correction
  run.json(`${path}.meta.json`, meta)
}

// ---- Selection matrix oracle ------------------------------------------------------------

interface SelectionSpec {
  name: string
  client: 'chat' | 'messages' | 'responses'
  model: string
  payload: Record<string, unknown>
  path: string
}

const selectionPayload = (client: SelectionSpec['client'], modelId: string, tool: boolean) => {
  if (client === 'chat') {
    return {
      model: modelId,
      messages: tool
        ? [
            { role: 'user', content: 'hello' },
            { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }] },
            { role: 'tool', tool_call_id: 'call_1', content: 'ok' },
          ]
        : [{ role: 'user', content: 'hello' }],
      ...(tool ? { tools: [{ type: 'function', function: { name: 'lookup', parameters: { type: 'object', properties: {} } } }] } : {}),
    }
  }
  if (client === 'messages') {
    return {
      model: modelId, max_tokens: 32,
      messages: tool
        ? [
            { role: 'user', content: 'hello' },
            { role: 'assistant', content: [{ type: 'tool_use', id: 'toolu_1', name: 'lookup', input: { query: 'q' } }] },
            { role: 'user', content: [{ type: 'tool_result', tool_use_id: 'toolu_1', content: 'ok' }] },
          ]
        : [{ role: 'user', content: 'hello' }],
      ...(tool ? { tools: [{ name: 'lookup', input_schema: { type: 'object', properties: {} } }] } : {}),
    }
  }
  return {
    model: modelId, store: false, input: tool
      ? [call('call_1', 'lookup', '{"query":"q"}'), output('call_1', 'ok'), user('now')]
      : [user('hello')],
    ...(tool ? { tools: [fnTool('lookup')] } : {}),
  }
}

const selectionClientPaths = { chat: '/chat/completions', messages: '/v1/messages', responses: '/responses' }
const selectionModels = { chat: mainModel, messages: messagesOnly, responses: responsesOnly }
const selectionCells = [
  ['chat', 'chat'], ['chat', 'messages'], ['chat', 'responses'],
  ['messages', 'chat'], ['messages', 'messages'], ['messages', 'responses'],
  ['responses', 'chat'], ['responses', 'messages'], ['responses', 'responses'],
] as const

function decisionFromPath(client: SelectionSpec['client'], path: string | null) {
  const clientProtocol = client === 'chat' ? 'OpenAiChat' : client === 'messages' ? 'AnthropicMessages' : 'OpenAiResponses'
  if (path === null) {
    return { tier: 'Translated', wire: 'CopilotResponses', clientProtocol, pathLabel: '/responses' }
  }
  const wire = path === '/chat/completions' ? 'CopilotChat' : path === '/v1/messages' ? 'CopilotMessages' : 'CopilotResponses'
  const tier = (client === 'chat' && wire === 'CopilotChat')
    || (client === 'messages' && wire === 'CopilotMessages')
    || (client === 'responses' && wire === 'CopilotResponses')
    ? 'PassthroughPatched' : 'Translated'
  return { tier, wire, clientProtocol, pathLabel: path }
}

const selectionOracle: Record<string, unknown> = { catalog, cells: {} }
const selectionCellsOut: Record<string, unknown> = {}
const crossWireReachDeltaCells: string[] = []
for (const [client, wireCell] of selectionCells) {
  for (const variant of ['minimal', 'tool']) {
    const name = `${client}-${wireCell}-${variant}`
    const modelId = selectionModels[wireCell]
    const payload = selectionPayload(client, modelId, variant === 'tool')
    const path = selectionClientPaths[client]
    const runOnce = async (config: Record<string, unknown>) => {
      await setConfig(run, config)
      const outcome = await exchange(payload, { path })
      const dispatch = outcome.dispatches[0]
      const body = dispatch ? null : (() => { try { return JSON.parse(outcome.body) } catch { return undefined } })()
      const rejection = dispatch ? null : {
        httpStatus: outcome.status,
        kind: 'InvalidRequest',
        message: body?.error?.message ?? null,
        param: body?.error?.param ?? null,
        code: body?.error?.code ?? null,
      }
      const decision = decisionFromPath(client, dispatch?.path ?? null)
      return {
        status: dispatch ? 200 : outcome.status,
        dispatchPath: dispatch?.path ?? null,
        pathLabel: decision.pathLabel,
        tier: decision.tier,
        wire: decision.wire,
        clientProtocol: decision.clientProtocol,
        rejection,
      }
    }
    const defaultOutcome = await runOnce({ responsesChatCompletionsFallback: false, useFunctionApplyPatch: true })
    const flaggedOutcome = client === 'responses' || wireCell === 'chat' && client === 'messages'
      ? await runOnce(fallbackConfig) : null
    // Goal 0010b: ghcp-only crossWireReach delta applied after the ghc-proxy reference run.
    // The six cross-wire cells select the translated Messages/Responses wire under reach on.
    const crossWireTargets: Record<string, { path: string; wire: string }> = {
      'chat-messages': { path: '/v1/messages', wire: 'CopilotMessages' },
      'chat-responses': { path: '/responses', wire: 'CopilotResponses' },
      'responses-messages': { path: '/v1/messages', wire: 'CopilotMessages' },
    }
    const ghcpDelta = (outcome: Record<string, unknown>) => {
      const target = crossWireTargets[`${client}-${wireCell}`]
      if (!target) return outcome
      return {
        status: 200,
        dispatchPath: target.path,
        pathLabel: target.path,
        tier: 'Translated',
        wire: target.wire,
        clientProtocol: outcome.clientProtocol,
        rejection: null,
      }
    }
    const defaultCell = ghcpDelta(defaultOutcome)
    const flaggedCell = flaggedOutcome ? ghcpDelta(flaggedOutcome) : null
    if (crossWireTargets[`${client}-${wireCell}`]) {
      crossWireReachDeltaCells.push(name)
    }
    selectionCellsOut[name] = {
      client, model: modelId, payload, stream: false,
      default: defaultCell,
      ...(flaggedCell ? { flagged: flaggedCell } : {}),
    }
  }
}
selectionOracle.cells = selectionCellsOut
run.json(`${dir}/selection.oracle.json`, selectionOracle)

// ---- Host route fixtures ---------------------------------------------------------------

const hostCatalog = [
  model('claude-haiku-4.5', ['/chat/completions', '/v1/messages'], {}, { max_output_tokens: 32000 }),
  model('claude-sonnet-5', ['/chat/completions'], { streaming: true }, { max_output_tokens: 32000 }),
  model('host-chat-tool', ['/chat/completions'],
    { tool_calls: true, parallel_tool_calls: true, streaming: true, vision: true, structured_outputs: true, reasoning_effort: ['low', 'medium', 'high'] },
    { max_output_tokens: 32000 }),
]
const hostDir = hostFixtures
const s1Upstream = readFileSync(join(run.root, 'bench/scenarios/s1/response.json'), 'utf8')
const s2Upstream = readFileSync(join(run.root, 'bench/scenarios/s2/response.sse'), 'utf8')

async function hostCase(
  name: string,
  request: Record<string, unknown>,
  options: {
    config?: Record<string, unknown>
    path?: string
    upstream?: string
    upstreamType?: string
    rawUpstream?: string
    runtimeDelta?: boolean
  } = {},
) {
  await setConfig(run, options.config ?? fallbackConfig)
  const outcome = await exchange(request, {
    catalog: hostCatalog,
    path: options.path ?? clientRequest,
    upstream: () => new Response(
      options.rawUpstream ?? options.upstream ?? s1Upstream,
      { headers: { 'content-type': options.upstreamType ?? (options.rawUpstream ? 'application/json' : jsonType) } }),
  })
  const basePath = `${hostDir}/${name}`
  run.json(`${basePath}.request.json`, request)
  const isStream = request.stream === true
  if (outcome.status === 200 && isStream) {
    const normalized = normalizeIds(outcome.body)
    run.write(`${basePath}.expected.sse`, normalized)
    run.write(`${basePath}.oracle.sse`, normalized)
  } else if (outcome.status === 200) {
    const normalized = normalizeIds(outcome.body)
    run.json(`${basePath}.expected.json`, JSON.parse(normalized))
    run.json(`${basePath}.oracle.json`, JSON.parse(normalized))
  } else {
    const parsed = JSON.parse(outcome.body)
    run.json(`${basePath}.oracle.json`, { status: outcome.status, body: parsed })
    run.json(`${basePath}.expected.json`, options.runtimeDelta ? runtimeErrorBody : parsed)
  }
  if (outcome.dispatches[0]) {
    const captured = JSON.parse(outcome.dispatches[0].body)
    run.json(`${basePath}.out.chat.json`, normalizedChat(captured))
  }
  run.json(`${basePath}.meta.json`, {
    requestStream: isStream,
    oracleStatus: outcome.status,
    expectedStatus: options.runtimeDelta ? 500 : outcome.status,
    upstreamCalls: outcome.dispatches.length,
  })
}

await hostCase('minimal', { model: 'claude-haiku-4.5', store: false, input: [user('hello')], stream: false })
await hostCase(
  'stream',
  { model: 'claude-haiku-4.5', store: false, input: [user('hello')], stream: true },
  { upstream: s2Upstream, upstreamType: sseType })
await hostCase(
  'tool',
  { model: 'host-chat-tool', store: false, input: [user('hello')], stream: false, tools: [fnTool('lookup')] },
  { upstream: JSON.stringify(chatResult({
    content: null,
    tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }],
  }, { model: 'host-chat-tool', choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }] }, finish_reason: 'tool_calls' }] })) })
await hostCase(
  'upstream-error',
  { model: 'claude-haiku-4.5', store: false, input: [user('hello')], stream: true },
  { upstream: 'data: {"type":"error","error":{"message":"Boom from upstream."}}\n\n', upstreamType: sseType })
await hostCase(
  'malformed-json',
  { model: 'claude-haiku-4.5', store: false, input: [user('hello')], stream: false },
  { rawUpstream: '{not json', runtimeDelta: true })
await hostCase('store-absent', { model: 'claude-haiku-4.5', input: [user('hello')], stream: false })
await hostCase('store-true', { model: 'claude-haiku-4.5', store: true, input: [user('hello')], stream: false })
await hostCase(
  'flag-off',
  { model: 'claude-sonnet-5', store: false, input: [user('hello')], stream: false },
  { config: { responsesChatCompletionsFallback: false, useFunctionApplyPatch: true } })
run.finish({
  normalization: {
    chatTokenField: 'max_tokens -> max_completion_tokens',
    interactionId: 'x-interaction-id -> trace-fixture-1',
    generatedIds: 'resp_/msg_/fc_/ctc_ <24hex> -> <prefix>_fixture_<n>; created_at -> 1700000000',
  },
  deltas: [{ id: 'cross-wire-reach', goal: '0010b', cells: crossWireReachDeltaCells }],
})
