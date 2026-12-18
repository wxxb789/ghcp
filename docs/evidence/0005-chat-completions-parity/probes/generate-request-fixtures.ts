// Request fixture oracle generator for Goal 0005 (ghc-proxy a2ace26, Bun 1.4.5).
// Usage: bun run generate-request-fixtures.ts Q:/repos/ghc-proxy Q:/repos/ghcp-wt/g0005
import fs from 'node:fs'
import path from 'node:path'

const root = process.argv[2] ?? 'Q:/repos/ghc-proxy'
const repo = process.argv[3] ?? 'Q:/repos/ghcp-wt/g0005'
const { parseOpenAIChatPayload } = await import(root + '/src/ingest/validation/openai-chat.ts')
const { normalizeChatRequestContext } = await import(root + '/src/core/capi/index.ts')
const { OpenAIChatAdapter } = await import(root + '/src/adapters/openai-chat-adapter.ts')

const allowlist = [
  'model', 'messages', 'max_completion_tokens', 'stop', 'stream', 'temperature', 'top_p', 'user',
  'tools', 'tool_choice', 'n', 'frequency_penalty', 'presence_penalty', 'logit_bias', 'logprobs',
  'response_format', 'seed', 'reasoning_effort', 'thinking_budget', 'stream_options',
]

const u = (c, extra = {}) => ({ role: 'user', content: c, ...extra })
const asst = (c, extra = {}) => ({ role: 'assistant', content: c, ...extra })
const sys = (c) => ({ role: 'system', content: c })
const M = '<system-reminder>\n__SUBAGENT_MARKER__{"session_id":"s1","agent_id":"a1","agent_type":"t"}\n</system-reminder>'
const LIMITS = { limits: { max_output_tokens: 32000 } }

const cases = []
const add = (name, body, options = {}) => cases.push({ name, body, headers: options.headers ?? {}, catalog: options.catalog ?? null })

// Message/content normalization
add('user-null', { model: 'm', messages: [u('x'), u(null)] })
add('user-empty-arr', { model: 'm', messages: [u('x'), u([])] })
add('sys-empty', { model: 'm', messages: [sys(''), u('x')] })
add('sys-null', { model: 'm', messages: [sys(null), u('x')] })
add('tool-empty', { model: 'm', messages: [u('x'), asst(null, { tool_calls: [{ id: 'a', type: 'function', function: { name: 'f', arguments: '{' } }] }), { role: 'tool', tool_call_id: 'a', content: '' }] })
add('tool-null', { model: 'm', messages: [u('x'), asst(null, { tool_calls: [{ id: 'a', type: 'function', function: { name: 'f', arguments: '' } }] }), { role: 'tool', tool_call_id: 'a', content: null }] })
add('asst-empty-no-tc', { model: 'm', messages: [u('x'), asst('')] })
add('asst-tc-empty', { model: 'm', messages: [u('x'), asst('y', { tool_calls: [] })] })
add('asst-null', { model: 'm', messages: [u('x'), asst(null)] })
add('parts', { model: 'm', messages: [u([{ type: 'text', text: 'a', extra: 1 }, { type: 'image_url', image_url: { url: 'data:x', detail: 'high', z: 2 } }])] })
add('parts-one-empty', { model: 'm', messages: [u([{ type: 'text', text: '' }, { type: 'image_url', image_url: { url: 'u' } }])] })
add('parts-one-empty-text', { model: 'm', messages: [u([{ type: 'text', text: 'a' }, { type: 'text', text: '' }])] })
add('img-nodetail', { model: 'm', messages: [u([{ type: 'image_url', image_url: { url: 'http://x' } }])] })
add('two-text', { model: 'm', messages: [u([{ type: 'text', text: 'a' }, { type: 'text', text: 'b' }])] })
add('tool-msg-parts', { model: 'm', messages: [u('x'), asst(null, { tool_calls: [{ id: 'a', type: 'function', function: { name: 'f', arguments: '{}' } }] }), { role: 'tool', tool_call_id: 'a', content: [{ type: 'text', text: 'r1' }] }] })
add('uid-plan', { model: 'm', messages: [u('x', { name: 'bob', tool_call_id: 'u1', extra: 3 })] })
add('name-field', { model: 'm', messages: [u('x', { name: 'bob' })] })
add('tc-extra', { model: 'm', messages: [u('x'), asst(null, { tool_calls: [{ id: 'a', type: 'function', index: 0, function: { name: 'f', arguments: '{}', z: 1 } }] })] })
add('lone-surrogate', { model: 'm', messages: [u('a\ud800'), asst(null, { tool_calls: [{ id: 'a', type: 'function', function: { name: 'f\ud800', arguments: 'a\udc00' } }] })] })
add('dev-role', { model: 'm', messages: [{ role: 'developer', content: 'd' }, sys('s'), u('x')] })
add('dup-sys', { model: 'm', messages: [u('x'), sys('s2'), u('y')] })
add('agent-turns', { model: 'm', messages: [u('x'), asst('y'), u('z')] })
add('user-only', { model: 'm', messages: [u('x')] })
add('stop-str', { model: 'm', messages: [u('x')], stop: 'END', n: null, user: null, stream: null, seed: 1, logprobs: false, temperature: 0, top_p: null })
add('stop-arr', { model: 'm', messages: [u('x')], stop: ['a', 'b'] })
add('stop-empty', { model: 'm', messages: [u('x')], stop: [] })
add('tools', { model: 'm', messages: [u('x')], tools: [{ type: 'function', function: { name: 'f', parameters: { type: 'object' }, strict: true }, extra: 1 }, { type: 'function', function: { name: 'g', description: 'd', parameters: {} } }], tool_choice: { type: 'function', function: { name: 'g', x: 1 }, y: 2 }, parallel_tool_calls: true })
add('tools-empty', { model: 'm', messages: [u('x')], tools: [], stop: [], logit_bias: { '1': 2 } })
add('rf-extra', { model: 'm', messages: [u('x')], response_format: { type: 'json_object', x: 1 } })
add('top-allowlist', { model: 'm', messages: [u('x')], metadata: { a: 1 }, store: true, prompt_cache_key: 'k', unknown_key: 1, logprobs: true, n: 1, seed: -5, frequency_penalty: -0.5, presence_penalty: 0.5, logit_bias: { '12': 100 } })
add('null-fields', { model: 'm', messages: [u('x')], metadata: null, store: null, prompt_cache_key: null, stop: null, user: null, tools: null, tool_choice: null, n: null, stream: null, frequency_penalty: null, presence_penalty: null, logit_bias: null, logprobs: null, response_format: null, seed: null, reasoning_effort: null, thinking_budget: null, temperature: null, top_p: null })
add('effort-explicit', { model: 'gpt-x', messages: [u('x')], thinking_budget: 30000, reasoning_effort: 'low' })
add('budget-base', { model: 'gpt-x', messages: [u('x')], thinking_budget: 8000 })
add('budget-24001', { model: 'claude-x', messages: [u('x')], thinking_budget: 24001 })
add('budget-only-null-effort', { model: 'claude-y', messages: [u('x')], thinking_budget: 100, reasoning_effort: null })
add('effort-only', { model: 'claude-x', messages: [u('x')], reasoning_effort: 'max' })
add('mct', { model: 'm', messages: [u('x')], max_completion_tokens: 50, max_tokens: 0, metadata: { a: 1 }, store: true, prompt_cache_key: 'k' })
add('max-tokens-alone', { model: 'm', messages: [u('x')], max_tokens: 5 })
add('max-tokens-zero', { model: 'm', messages: [u('x')], max_tokens: 0 })
add('mct-only', { model: 'm', messages: [u('x')], max_completion_tokens: 50 })
add('mct-null-max-tokens', { model: 'm', messages: [u('x')], max_completion_tokens: null, max_tokens: 5 })
add('mct-null-only', { model: 'm', messages: [u('x')], max_completion_tokens: null })
add('both-present-current-wins', { model: 'm', messages: [u('x')], max_completion_tokens: 50, max_tokens: 7 })
add('prompt-cache-retention', { model: 'm', messages: [u('x')], prompt_cache_retention: '24h' })
add('default-from-catalog', { model: 'm', messages: [u('x')] }, { catalog: { id: 'm', capabilities: LIMITS } })
add('catalog-no-limits', { model: 'm', messages: [u('x')] }, { catalog: { id: 'm' } })
add('explicit-zero-kept', { model: 'm', messages: [u('x')], max_completion_tokens: 0 }, { catalog: { id: 'm', capabilities: LIMITS } })
add('mct-with-catalog', { model: 'm', messages: [u('x')], max_completion_tokens: 50 }, { catalog: { id: 'm', capabilities: LIMITS } })
add('max-tokens-with-catalog', { model: 'm', messages: [u('x')], max_tokens: 5 }, { catalog: { id: 'm', capabilities: LIMITS } })
add('model-dashdot', { model: 'claude-opus-5-5', messages: [u('x')] }, { catalog: { id: 'claude-opus-5.5', capabilities: LIMITS } })
add('stream-false-opts', { model: 'm', messages: [u('x')], stream: false, stream_options: { include_usage: true } })
add('stream-opts-only', { model: 'm', messages: [u('x')], stream: true })
add('stream-true-options', { model: 'm', messages: [u('x')], stream: true, stream_options: { include_usage: false } })
add('stream-options-null', { model: 'm', messages: [u('x')], stream: true, stream_options: null })
add('tools-last-checkpoint', { model: 'm', messages: [u('x')], tools: [{ type: 'function', function: { name: 'f', parameters: {} } }, { type: 'function', function: { name: 'g', parameters: {} } }], stream: false })

// Legacy upgrade
add('functions-auto', { model: 'm', messages: [u('x')], functions: [{ name: 'f', parameters: {} }], function_call: 'auto' })
add('functions-none', { model: 'm', messages: [u('x')], functions: [{ name: 'f' }], function_call: 'none' })
add('functions-named', { model: 'm', messages: [u('x')], functions: [{ name: 'f', description: 'd', parameters: { type: 'object' } }, { name: 'g' }], function_call: { name: 'f' } })
add('functions-tool-choice-named', { model: 'm', messages: [u('x')], functions: [{ name: 'f', parameters: {} }], tool_choice: { type: 'function', function: { name: 'f' } } })
add('functions-tool-choice-named-tools-null', { model: 'm', messages: [u('x')], tools: null, functions: [{ name: 'f', parameters: {} }], tool_choice: { type: 'function', function: { name: 'f' } } })
add('functions-tool-choice-null-function-call', { model: 'm', messages: [u('x')], functions: [{ name: 'f', parameters: {} }], tool_choice: null, function_call: { name: 'f' } })
add('functions-and-tools', { model: 'm', messages: [u('x')], functions: [{ name: 'legacy' }], tools: [{ type: 'function', function: { name: 'cur', parameters: {} } }], function_call: 'auto', tool_choice: 'none' })
add('function-call-and-tool-choice', { model: 'm', messages: [u('x')], functions: [{ name: 'f' }], function_call: { name: 'zz' }, tools: [{ type: 'function', function: { name: 'cur', parameters: {} } }], tool_choice: { type: 'function', function: { name: 'cur' } } })
add('tool-choice-function-call-undeclared', { model: 'm', messages: [u('x')], tools: [{ type: 'function', function: { name: 'cur', parameters: {} } }], tool_choice: { type: 'function', function: { name: 'cur' } }, function_call: { name: 'zz' } })
add('assistant-function-call-one', { model: 'm', messages: [u('x'), asst(null, { function_call: { name: 'f', arguments: '{"a":1}' } }), { role: 'function', name: 'f', content: 'result' }] })
add('assistant-function-calls-three', { model: 'm', messages: [u('x'), asst(null, { function_call: { name: 'f', arguments: '{}' } }), { role: 'function', name: 'f', content: 'r1' }, u('y'), asst(null, { function_call: { name: 'g', arguments: '{}' } }), { role: 'function', name: 'g', content: 'r2' }, u('z'), asst(null, { function_call: { name: 'h', arguments: '{}' } }), { role: 'function', name: 'h', content: 'r3' }] })
add('assistant-function-call-unanswered', { model: 'm', messages: [u('x'), asst(null, { function_call: { name: 'f', arguments: '{}' } })] })
add('assistant-function-call-two-pending', { model: 'm', messages: [u('x'), asst(null, { function_call: { name: 'f', arguments: '{}' } }), asst(null, { function_call: { name: 'g', arguments: '{}' } }), { role: 'function', name: 'g', content: 'r2' }] })
add('functions-params-missing', { model: 'm', messages: [u('x')], functions: [{ name: 'f', description: 'd' }], function_call: 'auto' })
add('functions-empty', { model: 'm', messages: [u('x')], functions: [], function_call: 'auto' })
add('removed-marker-before-checkpoint', { model: 'm', messages: [sys('sys'), u(M), u('do it'), asst('ok'), u('next')] })
add('removed-null-user-before-checkpoint', { model: 'm', messages: [u(null), asst(null)] })
add('removed-empty-array-user-before-checkpoint', { model: 'm', messages: [u([]), asst('y'), u('z', { tool_call_id: 't' })] })
add('removed-empty-string-before-checkpoint', { model: 'm', messages: [u(''), asst('y'), u('z')] })
add('removed-empty-system-before-checkpoint', { model: 'm', messages: [sys(''), u('x'), sys('none')] })
add('tool-call-id-user-after-removed', { model: 'm', messages: [u(''), u('z', { tool_call_id: 't' }), asst('ok')] })
add('legacy-function-after-removed-message', { model: 'm', functions: [{ name: 'f', parameters: {} }], messages: [u(''), u('q'), asst(null, { function_call: { name: 'f', arguments: '{}' } }), { role: 'function', name: 'f', content: 'r' }, u('next')] })

// Markers and headers
add('marker-user', { model: 'm', messages: [u('hello ' + M + ' world')] })
add('marker-only', { model: 'm', messages: [sys('sys'), u(M)] })
add('marker-header-user', { model: 'm', messages: [u('q ' + M)] }, { headers: { 'x-interaction-type': 'conversation-user', 'x-session-id': 'root' } })
add('marker-header-agent', { model: 'm', messages: [u('q ' + M)] }, { headers: { 'x-interaction-type': 'conversation-background', 'x-agent-task-id': 'T' } })
add('marker-noagent', { model: 'm', messages: [u('q __SUBAGENT_MARKER__{"session_id":"s9"} tail')] })
add('marker-array', { model: 'm', messages: [u('q __SUBAGENT_MARKER__[1] tail')] })
add('marker-badjson', { model: 'm', messages: [u('q __SUBAGENT_MARKER__{bad} tail')] })
add('marker-in-asst', { model: 'm', messages: [u('q'), asst('r ' + M)] })
add('marker-two', { model: 'm', messages: [u('a __SUBAGENT_MARKER__{"session_id":"first"} b'), u('c __SUBAGENT_MARKER__{"session_id":"second"} d')] })
add('marker-trim', { model: 'm', messages: [u('\uFEFFa\u0085 __SUBAGENT_MARKER__{"session_id":"s"} \u0085\u00a0\u2028\u180Eb')] })
add('marker-far', { model: 'm', messages: [u('q __SUBAGENT_MARKER__ text {"agent_id":7} z')] })
add('marker-empty-obj', { model: 'm', messages: [u('q __SUBAGENT_MARKER__{} z')] })
add('marker-null', { model: 'm', messages: [u('q __SUBAGENT_MARKER__null {"x":1} z')] })
add('marker-part', { model: 'm', messages: [u([{ type: 'text', text: '__SUBAGENT_MARKER__{"session_id":"p"}' }, { type: 'text', text: 'keep' }])] })
add('marker-part-img', { model: 'm', messages: [u([{ type: 'text', text: '__SUBAGENT_MARKER__{"session_id":"p"}' }, { type: 'image_url', image_url: { url: 'u' } }])] })
add('marker-asst-tc', { model: 'm', messages: [u('x'), asst('__SUBAGENT_MARKER__{"session_id":"p"}', { tool_calls: [{ id: 'a', type: 'function', function: { name: 'f', arguments: '{}' } }] }), { role: 'tool', tool_call_id: 'a', content: 'ok' }] })
add('reminder-nested', { model: 'm', messages: [u('<system-reminder>A</system-reminder> mid <system-reminder> __SUBAGENT_MARKER__{"session_id":"r"} </system-reminder> end')] })
add('reminder-noclose', { model: 'm', messages: [u('<system-reminder> __SUBAGENT_MARKER__{"session_id":"r"} tail')] })
add('marker-strjson', { model: 'm', messages: [u('__SUBAGENT_MARKER__{"session_id":"a}b\\"c"} t')] })
add('marker-part-multi', { model: 'm', messages: [u([{ type: 'text', text: '__SUBAGENT_MARKER__{"session_id":"p"} x' }, { type: 'text', text: 'keep' }])] })
add('agent0', { model: 'm', messages: [u('q __SUBAGENT_MARKER__{"agent_id":0,"session_id":"s"} z')] })
add('agent-false', { model: 'm', messages: [u('q __SUBAGENT_MARKER__{"agent_id":false,"session_id":"s"} z')] })
add('empty-type-marker', { model: 'm', messages: [u('q ' + M)] }, { headers: { 'x-interaction-type': '' } })
add('empty-csid', { model: 'm', messages: [u('x')] }, { headers: { 'x-client-session-id': '', 'x-session-id': 's' } })
add('empty-agent-task-marker', { model: 'm', messages: [u('q ' + M)] }, { headers: { 'x-agent-task-id': '' } })
add('empty-interaction-id', { model: 'm', messages: [u('x')] }, { headers: { 'x-interaction-id': '' } })
add('hdrs', { model: 'm', messages: [u('x')] }, { headers: { 'x-interaction-type': 'weird', 'x-agent-task-id': 'T', 'x-interaction-id': 'IID', 'x-parent-agent-id': 'P', 'x-client-machine-id': 'MID', 'x-client-session-id': 'CS', 'x-session-id': 'SS' } })
add('hdr-empty', { model: 'm', messages: [u('x')] }, { headers: { 'x-interaction-type': '' } })
add('hdr-session-alias', { model: 'm', messages: [u('x')] }, { headers: { 'x-session-id': 'SS' } })
add('vision-on', { model: 'm', messages: [u([{ type: 'image_url', image_url: { url: 'http://x' } }])] })
add('hdr-agent', { model: 'm', messages: [u('x')] }, { headers: { 'x-interaction-type': 'conversation-agent' } })
add('hdr-subagent', { model: 'm', messages: [u('x')] }, { headers: { 'x-interaction-type': 'conversation-subagent' } })
add('hdr-background', { model: 'm', messages: [u('x')] }, { headers: { 'x-interaction-type': 'conversation-background' } })
add('hdr-user', { model: 'm', messages: [asst('y')] }, { headers: { 'x-interaction-type': 'conversation-user' } })

function clean(value) {
  return JSON.parse(JSON.stringify(value))
}

function resolveModel(model, catalog) {
  if (!catalog || typeof model !== 'string') return model
  if (model === catalog.id) return model
  return model.replaceAll('.', '-') === catalog.id.replaceAll('.', '-') ? catalog.id : model
}

function selectedModelFor(model, catalog) {
  return catalog && model === catalog.id ? catalog : undefined
}

function shapeOracle(body, headers, catalog) {
  const payload = parseOpenAIChatPayload(structuredClone(body))
  const ctx = normalizeChatRequestContext(payload, new Headers(headers))
  payload.model = resolveModel(payload.model, catalog)
  const selected = selectedModelFor(payload.model, catalog)
  if (payload.max_tokens == null) {
    payload.max_tokens = selected?.capabilities?.limits?.max_output_tokens
  }
  const plan = new OpenAIChatAdapter().toCapiPlan(payload, { requestContext: ctx })
  return { payload: clean(plan.payload), plan, ctx }
}

function shapeExpected(currentBody, headers, catalog, desiredMax) {
  const payload = parseOpenAIChatPayload(structuredClone(currentBody))
  const ctx = normalizeChatRequestContext(payload, new Headers(headers))
  payload.model = resolveModel(payload.model, catalog)
  const plan = new OpenAIChatAdapter().toCapiPlan(payload, { requestContext: ctx })
  const out = clean(plan.payload)
  delete out.max_tokens
  if (desiredMax !== undefined) out.max_completion_tokens = desiredMax
  return { payload: out, plan }
}

function upgradeToCurrentBody(body) {
  const current = structuredClone(body)

  const mct = body.max_completion_tokens
  const mt = body.max_tokens
  let desiredMax
  if (mct !== undefined && mct !== null) desiredMax = mct
  else if (mt !== undefined && mt !== null) desiredMax = mt

  delete current.max_tokens
  delete current.max_completion_tokens

  const functions = body.functions
  const tools = body.tools
  const hasFunctions = functions !== undefined && functions !== null
  if (functions !== undefined && functions !== null) {
    if (tools !== undefined && tools !== null) {
      delete current.functions
    }
    else {
      current.tools = functions.map(fn => {
        const fnOut = { name: fn.name }
        if (fn.description !== undefined) fnOut.description = fn.description
        if (fn.parameters !== undefined) fnOut.parameters = fn.parameters
        return { type: 'function', function: fnOut }
      })
      delete current.functions
    }
  }
  else {
    delete current.functions
  }

  if (tools === null && !hasFunctions) delete current.tools

  const fc = body.function_call
  const tc = body.tool_choice
  const hasFunctionCall = fc !== undefined && fc !== null
  if (fc !== undefined && fc !== null) {
    if (tc !== undefined && tc !== null) {
      delete current.function_call
    }
    else {
      current.tool_choice = typeof fc === 'string' ? fc : { type: 'function', function: { name: fc.name } }
      delete current.function_call
    }
  }
  else {
    delete current.function_call
  }

  if (tc === null && !hasFunctionCall) delete current.tool_choice

  const messages = Array.isArray(body.messages) ? body.messages : []
  const pending = []
  const callId = new Map()
  messages.forEach((message, index) => {
    if (!message || typeof message !== 'object') return
    if (message.role === 'assistant' && message.function_call && typeof message.function_call === 'object') {
      pending.push(index)
      callId.set(index, `call_fn_${index}`)
    }
    else if (message.role === 'function') {
      if (pending.length > 0) {
        const assistantIndex = pending.pop()
        callId.set(index, `call_fn_${assistantIndex}`)
      }
    }
  })

  current.messages = messages.map((message, index) => {
    if (!message || typeof message !== 'object') return message
    if (message.role === 'assistant' && message.function_call && typeof message.function_call === 'object') {
      const copy = structuredClone(message)
      const legacy = copy.function_call
      delete copy.function_call
      if (!(message.tool_calls !== undefined && message.tool_calls !== null)) {
        copy.tool_calls = [{
          id: `call_fn_${index}`,
          type: 'function',
          function: { name: legacy.name, arguments: legacy.arguments },
        }]
      }
      return copy
    }
    if (message.role === 'function') {
      return {
        role: 'tool',
        tool_call_id: callId.get(index) ?? `call_fn_${index}`,
        content: message.content,
      }
    }
    const copy = structuredClone(message)
    if (copy.function_call === null) delete copy.function_call
    return copy
  })

  return { current, desiredMax }
}

function computeEffects(body, catalog, resolvedModel) {
  const effects = new Set()
  const nonNull = v => v !== undefined && v !== null
  const limit = selectedModelFor(resolvedModel, catalog)?.capabilities?.limits?.max_output_tokens
  const hasInputToken = nonNull(body.max_completion_tokens) || nonNull(body.max_tokens)
  if (nonNull(body.max_tokens)) effects.add('deprecated_field_upgraded:max_tokens')
  if (nonNull(body.functions)) effects.add('deprecated_field_upgraded:functions')
  if (nonNull(body.function_call)) effects.add('deprecated_field_upgraded:function_call')
  for (const message of Array.isArray(body.messages) ? body.messages : []) {
    if (!message || typeof message !== 'object') continue
    if (message.role === 'assistant' && message.function_call && typeof message.function_call === 'object') {
      effects.add('deprecated_field_upgraded:messages[*].function_call')
    }
    if (message.role === 'function') effects.add('deprecated_field_upgraded:messages[*].role')
  }
  if (!hasInputToken && limit !== undefined && limit !== null) effects.add('chat.max_completion_tokens_defaulted')
  if (nonNull(body.prompt_cache_retention)) effects.add('lossy_field_ignored:prompt_cache_retention')
  if (nonNull(body.stream_options)) effects.add('lossy_field_ignored:stream_options')

  const skipTop = new Set(['max_tokens', 'functions', 'function_call', 'prompt_cache_retention', 'stream_options'])
  for (const [key, value] of Object.entries(body)) {
    if (allowlist.includes(key) || skipTop.has(key)) continue
    if (nonNull(value)) effects.add(`lossy_field_ignored:${key}`)
  }

  for (const message of Array.isArray(body.messages) ? body.messages : []) {
    if (!message || typeof message !== 'object' || Array.isArray(message)) continue
    const role = message.role
    for (const [key, value] of Object.entries(message)) {
      if (!nonNull(value)) continue
      if (key === 'role' || key === 'content') continue
      if (key === 'tool_calls') {
        if (Array.isArray(value)) {
          for (const toolCall of value) {
            if (!toolCall || typeof toolCall !== 'object') continue
            for (const [tcKey, tcValue] of Object.entries(toolCall)) {
              if (!['id', 'type', 'function'].includes(tcKey) && nonNull(tcValue)) {
                effects.add(`lossy_field_ignored:messages[*].tool_calls[*].${tcKey}`)
              }
            }
            if (toolCall.function && typeof toolCall.function === 'object') {
              for (const [fnKey, fnValue] of Object.entries(toolCall.function)) {
                if (!['name', 'arguments'].includes(fnKey) && nonNull(fnValue)) {
                  effects.add(`lossy_field_ignored:messages[*].tool_calls[*].function.${fnKey}`)
                }
              }
            }
          }
        }
        continue
      }
      if (key === 'tool_call_id') {
        if (role !== 'tool') effects.add('lossy_field_ignored:messages[*].tool_call_id')
        continue
      }
      if (key === 'name') {
        if (role !== 'function') effects.add('lossy_field_ignored:messages[*].name')
        continue
      }
      if (key === 'function_call') {
        if (role !== 'assistant') effects.add('lossy_field_ignored:messages[*].function_call')
        continue
      }
      effects.add(`lossy_field_ignored:messages[*].${key}`)
    }
    if (Array.isArray(message.content)) {
      for (const part of message.content) {
        if (!part || typeof part !== 'object') continue
        for (const [partKey, partValue] of Object.entries(part)) {
          if (!['type', 'text', 'image_url'].includes(partKey) && nonNull(partValue)) {
            effects.add(`lossy_field_ignored:messages[*].content[*].${partKey}`)
          }
        }
        if (part.image_url && typeof part.image_url === 'object') {
          for (const [imgKey, imgValue] of Object.entries(part.image_url)) {
            if (!['url', 'detail'].includes(imgKey) && nonNull(imgValue)) {
              effects.add(`lossy_field_ignored:messages[*].content[*].image_url.${imgKey}`)
            }
          }
        }
      }
    }
  }

  if (Array.isArray(body.tools)) {
    for (const tool of body.tools) {
      if (!tool || typeof tool !== 'object') continue
      for (const [key, value] of Object.entries(tool)) {
        if (!['type', 'function'].includes(key) && nonNull(value)) effects.add(`lossy_field_ignored:tools[*].${key}`)
      }
      if (tool.function && typeof tool.function === 'object') {
        for (const [key, value] of Object.entries(tool.function)) {
          if (!['name', 'description', 'parameters'].includes(key) && nonNull(value)) effects.add(`lossy_field_ignored:tools[*].function.${key}`)
        }
      }
    }
  }
  if (Array.isArray(body.functions)) {
    for (const fn of body.functions) {
      if (!fn || typeof fn !== 'object') continue
      for (const [key, value] of Object.entries(fn)) {
        if (!['name', 'description', 'parameters'].includes(key) && nonNull(value)) effects.add(`lossy_field_ignored:functions[*].${key}`)
      }
    }
  }
  if (body.response_format && typeof body.response_format === 'object' && !Array.isArray(body.response_format)) {
    for (const [key, value] of Object.entries(body.response_format)) {
      if (key !== 'type' && nonNull(value)) effects.add(`lossy_field_ignored:response_format.${key}`)
    }
  }
  return [...effects].sort()
}

function expectedHeaders(plan, headers, payload) {
  const rc = plan.requestContext ?? {}
  const lower = new Map(Object.entries(headers).map(([k, v]) => [k.toLowerCase(), v]))
  const out = { 'X-Initiator': plan.initiator }
  const put = (name, value) => {
    if (value) out[name] = typeof value === 'string' ? value : String(value)
  }
  put('X-Interaction-Type', rc.interactionType)
  put('X-Agent-Task-Id', rc.agentTaskId)
  put('X-Parent-Agent-Id', rc.parentAgentTaskId)
  put('X-Client-Session-Id', rc.clientSessionId)
  if (!lower.has('x-interaction-id') && rc.interactionId) out['X-Interaction-Id'] = '<uuid>'
  else put('X-Interaction-Id', rc.interactionId)
  put('X-Client-Machine-Id', rc.clientMachineId)
  const vision = Array.isArray(payload.messages) && payload.messages.some(m => Array.isArray(m.content) && m.content.some(p => p && p.type === 'image_url'))
  if (vision) out['copilot-vision-request'] = 'true'
  return out
}

function canonical(value) {
  if (Array.isArray(value)) return value.map(canonical)
  if (value && typeof value === 'object') {
    const out = {}
    for (const key of Object.keys(value).sort()) out[key] = canonical(value[key])
    return out
  }
  if (typeof value === 'number') return Object.is(value, -0) ? 0 : value
  return value
}

function deepEqual(a, b) {
  return JSON.stringify(canonical(a)) === JSON.stringify(canonical(b))
}

function escapePointer(key) {
  return String(key).replaceAll('~', '~0').replaceAll('/', '~1')
}

function jsonPatch(from, to, pointer = '') {
  if (deepEqual(from, to)) return []
  const bothObjects = from && to && typeof from === 'object' && typeof to === 'object' && !Array.isArray(from) && !Array.isArray(to)
  if (!bothObjects) {
    return [{ op: 'replace', path: pointer, value: to }]
  }
  const ops = []
  for (const key of Object.keys(from)) {
    if (!(key in to)) ops.push({ op: 'remove', path: pointer + '/' + escapePointer(key) })
  }
  for (const key of Object.keys(to)) {
    if (!(key in from)) ops.push({ op: 'add', path: pointer + '/' + escapePointer(key), value: to[key] })
    else if (!deepEqual(from[key], to[key])) {
      ops.push(...jsonPatch(from[key], to[key], pointer + '/' + escapePointer(key)))
    }
  }
  return ops
}

function hasLegacyInput(body) {
  if (body.functions !== undefined && body.functions !== null) return true
  if (body.function_call !== undefined && body.function_call !== null) return true
  return (body.messages ?? []).some(m => m && (m.role === 'function' || (m.role === 'assistant' && m.function_call && typeof m.function_call === 'object')))
}

const outDir = path.join(repo, 'tests', 'Ghcp.CodecTests', 'Fixtures', 'CopilotChatWire')
fs.mkdirSync(outDir, { recursive: true })

let failures = 0
for (const testCase of cases) {
  const { name, body, headers, catalog } = testCase
  let oracle
  try {
    oracle = shapeOracle(body, headers, catalog).payload
  } catch (error) {
    oracle = error?.body ?? { error: { message: String(error?.message ?? error) } }
  }

  const { current, desiredMax } = upgradeToCurrentBody(body)
  const resolvedModel = resolveModel(body.model, catalog)
  const limit = selectedModelFor(resolvedModel, catalog)?.capabilities?.limits?.max_output_tokens
  let finalDesiredMax = desiredMax
  if (finalDesiredMax === undefined && limit !== undefined && limit !== null) finalDesiredMax = limit

  let expectedPlan
  let expected
  try {
    expectedPlan = shapeExpected(current, headers, catalog, finalDesiredMax)
    expected = expectedPlan.payload
  } catch (error) {
    // functions[*] allows parameters to be absent, but the upgraded tools[*] shape that
    // ghcp emits keeps parameters as sent. The oracle cannot parse that upgraded body as
    // a current request, so derive the expected payload from the oracle original plus the
    // documented legacy-upgrade delta.
    const hasMissingParams = Array.isArray(body.functions)
      && body.functions.some(fn => fn && typeof fn === 'object' && fn.parameters === undefined)
    if (!hasMissingParams) {
      console.error('EXPECTED SHAPE FAILED', name, error?.status, JSON.stringify(error?.body ?? error?.message))
      failures++
      continue
    }
    const oracleShape = shapeOracle(body, headers, catalog)
    expected = structuredClone(oracleShape.payload)
    if (Array.isArray(body.functions) && !(body.tools !== undefined && body.tools !== null)) {
      expected.tools = body.functions.map(fn => {
        const fnOut = { name: fn.name }
        if (fn.description !== undefined) fnOut.description = fn.description
        if (fn.parameters !== undefined) fnOut.parameters = fn.parameters
        return { type: 'function', function: fnOut }
      })
    }
    if (body.function_call !== undefined && body.function_call !== null && !(body.tool_choice !== undefined && body.tool_choice !== null)) {
      expected.tool_choice = typeof body.function_call === 'string'
        ? body.function_call
        : { type: 'function', function: { name: body.function_call.name } }
    }
    if (Array.isArray(expected.tools) && expected.tools.length > 0) {
      expected.tools[expected.tools.length - 1].copilot_cache_control = { type: 'ephemeral' }
    }
    delete expected.max_tokens
    if (finalDesiredMax !== undefined) expected.max_completion_tokens = finalDesiredMax
    expectedPlan = { payload: expected, plan: oracleShape.plan }
  }
  const patch = jsonPatch(oracle, expected)
  const deltas = []
  if (hasLegacyInput(body)) {
    deltas.push({ id: 'legacy-upgrade', patch })
  } else if (patch.length > 0) {
    const touchesToken = Object.hasOwn(body, 'max_tokens') || Object.hasOwn(body, 'max_completion_tokens') || Object.hasOwn(oracle, 'max_tokens') || Object.hasOwn(expected, 'max_completion_tokens')
    if (!touchesToken) {
      console.error('UNEXPECTED DIFF', name, JSON.stringify(patch).slice(0, 400))
      failures++
    }
    deltas.push({ id: touchesToken ? 'chat-token-field' : 'legacy-upgrade', patch })
  }

  const meta = {
    inboundHeaders: headers,
    catalog,
    expectedHeaders: expectedHeaders(expectedPlan.plan, headers, expected),
    expectedEffects: computeEffects(body, catalog, resolvedModel),
    oracleStatus: 200,
    sources: [
      'src/ingest/validation/openai-chat.ts:16-140',
      'src/ingest/openai-chat.ts:7-17',
      'src/adapters/openai-chat-adapter.ts:162-198',
      'src/core/capi/plan-builder.ts:26-348',
      'src/core/capi/profile.ts:15-111',
      'src/core/capi/request-context.ts:23-93',
      'src/routes/chat-completions/handler.ts:40-47',
    ],
    deltas,
  }

  try {
    shapeOracle(body, headers, catalog)
  } catch (error) {
    meta.oracleStatus = error?.status ?? 400
  }

  fs.writeFileSync(path.join(outDir, `${name}.in.json`), JSON.stringify(body) + '\n')
  fs.writeFileSync(path.join(outDir, `${name}.oracle.json`), JSON.stringify(oracle) + '\n')
  fs.writeFileSync(path.join(outDir, `${name}.out.chat.json`), JSON.stringify(expected) + '\n')
  fs.writeFileSync(path.join(outDir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
}

// S1 upstream fixture (bench/scenarios/s1)
const s1Body = JSON.parse(fs.readFileSync(path.join(repo, 'bench', 'scenarios', 's1', 'request.json'), 'utf8'))
const s1Headers = {}
const s1Oracle = shapeOracle(s1Body, s1Headers, null).payload
const { current: s1Current, desiredMax: s1Desired } = upgradeToCurrentBody(s1Body)
const s1ExpectedPlan = shapeExpected(s1Current, s1Headers, null, s1Desired)
const s1Expected = s1ExpectedPlan.payload
const s1Patch = jsonPatch(s1Oracle, s1Expected)
const s1Deltas = []
if (s1Patch.length > 0) {
  const s1TouchesToken = Object.hasOwn(s1Body, 'max_tokens') || Object.hasOwn(s1Body, 'max_completion_tokens') || Object.hasOwn(s1Oracle, 'max_tokens') || Object.hasOwn(s1Expected, 'max_completion_tokens')
  s1Deltas.push({ id: s1TouchesToken ? 'chat-token-field' : 'legacy-upgrade', patch: s1Patch })
}
const s1Meta = {
  inboundHeaders: s1Headers,
  catalog: null,
  expectedHeaders: expectedHeaders(s1ExpectedPlan.plan, s1Headers, s1Expected),
  expectedEffects: computeEffects(s1Body, null, s1Body.model),
  oracleStatus: 200,
  sources: [
    'src/adapters/openai-chat-adapter.ts:162-198',
    'src/core/capi/plan-builder.ts:26-348',
  ],
  deltas: s1Deltas,
}
fs.writeFileSync(path.join(repo, 'bench', 'scenarios', 's1', 'upstream.chat.json'), JSON.stringify(s1Expected) + '\n')
fs.writeFileSync(path.join(repo, 'bench', 'scenarios', 's1', 'upstream.chat.oracle.json'), JSON.stringify(s1Oracle) + '\n')
fs.writeFileSync(path.join(repo, 'bench', 'scenarios', 's1', 'upstream.chat.meta.json'), JSON.stringify(s1Meta, null, 2) + '\n')

console.log(`generated ${cases.length} request fixtures, failures=${failures}`)
process.exit(failures === 0 ? 0 : 1)
