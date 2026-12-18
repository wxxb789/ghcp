import fs from 'node:fs'
import path from 'node:path'
import { normalizeAnthropicRequestContext } from 'file:///Q:/repos/ghc-proxy/src/core/capi/request-context.ts'
import { processAnthropicBetaHeader } from 'file:///Q:/repos/ghc-proxy/src/transform/beta-headers.ts'
import { modelCache } from 'file:///Q:/repos/ghc-proxy/src/state/model-cache.ts'
import { rewriteModel } from 'file:///Q:/repos/ghc-proxy/src/transform/model-rewrite.ts'
import {
  convertEnabledThinkingToAdaptive,
  filterThinkingBlocksForNativeMessages,
  sanitizeOutputConfig,
  reduceOutputFormatForNativeMessages,
  sanitizeExclusiveSamplingParams,
  sanitizeCacheControl,
} from 'file:///Q:/repos/ghc-proxy/src/transform/sanitize.ts'
import { clampMessagesOutputTokens } from 'file:///Q:/repos/ghc-proxy/src/transform/parameter-filter.ts'
import { sanitizeNativeMessagesPayloadForCopilot } from 'file:///Q:/repos/ghc-proxy/src/routes/messages/strategies/native-messages.ts'

const dir = 'Q:/repos/ghcp-wt/g0006/tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire'
fs.mkdirSync(dir, { recursive: true })

const catalogA = [
  { id: 'claude-opus-5.5', vendor: 'Anthropic', name: 'Claude Opus 5.5', supported_endpoints: ['/chat/completions', '/v1/messages', '/responses'], capabilities: { supports: { adaptive_thinking: true, structured_outputs: true, reasoning_effort: ['low', 'medium', 'high'] }, limits: { max_output_tokens: 32000 } } },
  { id: 'claude-sonnet-5.5', vendor: 'Anthropic', name: 'Claude Sonnet 5.5', supported_endpoints: ['/chat/completions', '/v1/messages'], capabilities: { supports: { structured_outputs: true, reasoning_effort: ['low', 'medium'] }, limits: { max_output_tokens: 16000 } } },
  { id: 'claude-haiku-5.5', vendor: 'Anthropic', name: 'Claude Haiku 5.5', supported_endpoints: ['/chat/completions', '/v1/messages'], capabilities: { supports: {}, limits: {} } },
  { id: 'claude-haiku-4.5', vendor: 'Anthropic', name: 'Claude Haiku 4.5', supported_endpoints: ['/chat/completions', '/v1/messages'], capabilities: { limits: { max_output_tokens: 32000 } } },
  { id: 'claude-sonnet-4.5', vendor: null, name: 'Claude Sonnet 4.5', supported_endpoints: ['/v1/messages'], capabilities: { supports: { structured_outputs: true }, limits: {} } },
  { id: 'gpt-4.1', vendor: 'OpenAI', name: 'GPT 4.1', supported_endpoints: ['/chat/completions'], capabilities: { supports: {}, limits: {} } },
]

const base = (extra = {}) => ({
  model: 'claude-opus-5.5',
  max_tokens: 100,
  messages: [{ role: 'user', content: 'hi' }],
  ...extra,
})

const marker = '__SUBAGENT_MARKER__{"agent_id":"agent-1","session_id":"sess-1"}'
const imageBlock = { type: 'image', source: { type: 'base64', media_type: 'image/png', data: 'aGk=' } }
const searchBlock = { type: 'search_result', source: 'src', title: 'Title', content: [{ type: 'text', text: '  body part  ' }, { type: 'text', text: '' }] }
const docBlock = { type: 'document', source: { type: 'text', data: '  doc text  ' } }
const toolRefBlock = { type: 'tool_reference', tool_name: 'deferred' }
const textBlock = (text) => ({ type: 'text', text })
const toolResult = (content, type = 'tool_result') => ({ type, tool_use_id: 'tu-1', content })

const cases = {}
const add = (name, input, opts = {}) => {
  cases[name] = { input, ...opts }
}

add('basic', base())
add('dash-model', base({ model: 'claude-opus-5-5' }))
add('thinking-adaptive', base({ thinking: { type: 'enabled', budget_tokens: 30000 } }))
add('thinking-adaptive-medium', base({ thinking: { type: 'enabled', budget_tokens: 10000 } }))
add('thinking-adaptive-low', base({ thinking: { type: 'enabled', budget_tokens: 1000 } }))
add('thinking-adaptive-explicit-effort', base({ thinking: { type: 'enabled', budget_tokens: 30000 }, output_config: { effort: 'low' } }))
add('thinking-adaptive-no-capability', base({ model: 'claude-sonnet-5.5', thinking: { type: 'enabled', budget_tokens: 30000 } }))
add('thinking-adaptive-rejecting-model', base({ model: 'claude-sonnet-4.5', thinking: { type: 'enabled', budget_tokens: 30000 } }), {
  catalog: catalogA.map((m) => m.id === 'claude-sonnet-4.5' ? { ...m, capabilities: { supports: { adaptive_thinking: true, structured_outputs: true }, limits: {} } } : m),
})
add('thinking-adaptive-derived-clamp', base({ model: 'claude-sonnet-5.5', thinking: { type: 'enabled', budget_tokens: 30000 } }))
add('thinking-filter-keep', base({ messages: [{ role: 'assistant', content: [{ type: 'thinking', thinking: 'real', signature: 'sig' }, textBlock('ok')] }] }))
add('thinking-filter-drop-placeholder', base({ messages: [{ role: 'assistant', content: [{ type: 'thinking', thinking: 'Thinking...', signature: 'sig' }, textBlock('ok')] }] }))
add('thinking-filter-drop-empty-thinking', base({ messages: [{ role: 'assistant', content: [{ type: 'thinking', thinking: '', signature: 'sig' }, textBlock('ok')] }] }))
add('thinking-filter-drop-signature-at', base({ messages: [{ role: 'assistant', content: [{ type: 'thinking', thinking: 'real', signature: 'abc@def' }, textBlock('ok')] }] }))
add('thinking-filter-drop-signature-cm1', base({ messages: [{ role: 'assistant', content: [{ type: 'thinking', thinking: 'real', signature: 'cm1#abc' }, textBlock('ok')] }] }))
add('thinking-filter-drop-signature-empty', base({ messages: [{ role: 'assistant', content: [{ type: 'thinking', thinking: 'real', signature: '' }, textBlock('ok')] }] }))
add('thinking-filter-drop-signature-missing', base({ messages: [{ role: 'assistant', content: [{ type: 'thinking', thinking: 'real' }, textBlock('ok')] }] }))
add('thinking-filter-assistant-message', base({ messages: [{ role: 'assistant', content: [{ type: 'thinking', thinking: 'Thinking...' }] }] }))
add('outcfg-rejecting', base({ model: 'claude-haiku-4.5', output_config: { effort: 'high', x: 1 } }))
add('effort-null', base({ output_config: { effort: null, x: 1 } }))
add('effort-with-format-null', base({ output_config: { effort: null, format: { type: 'json_schema', schema: {} } } }))
add('effort-with-format-absent', base({ output_config: { format: { type: 'json_schema', schema: {} } } }))
add('effort-low-clamp', base({ output_config: { effort: 'xhigh' } }))
add('effort-adjusted-up', base({ model: 'claude-sonnet-5.5', output_config: { effort: 'high' } }))
add('effort-advertised-keep', base({ output_config: { effort: 'low' } }))
add('effort-empty-advertised-keep', base({ model: 'claude-haiku-5.5', output_config: { effort: 'xhigh' } }))
add('format-name-reduced', base({ output_config: { effort: 'high', format: { type: 'json_schema', schema: { type: 'object' }, name: 'label' } } }))
add('cache', base({
  system: [{ type: 'text', text: 'sys', cache_control: { type: 'ephemeral', ttl: '1h' } }],
  messages: [{ role: 'user', content: [textBlock('hi'), { ...textBlock('yo'), cache_control: { type: 'ephemeral', ttl: '5m' } }], cache_control: { type: 'ephemeral', scope: 'global' } }],
  tools: [{ name: 't', input_schema: { type: 'object' }, cache_control: { type: 'ephemeral', ttl: '1h' } }],
}))
add('cc-ttl', base({ system: [{ type: 'text', text: 's', cache_control: { ttl: '1h' } }] }))
add('cc-empty-array', base({ messages: [{ role: 'user', content: 'x', cache_control: [] }] }))
add('cc-nonempty-array', base({ messages: [{ role: 'user', content: 'x', cache_control: ['a'] }] }))
add('cc-string', base({ messages: [{ role: 'user', content: 'x', cache_control: 'keep' }] }))
add('cc-nested-tool-result', base({ messages: [{ role: 'user', content: [toolResult([{ ...textBlock('r'), cache_control: { type: 'ephemeral', ttl: '1h' } }])] }] }))
add('marker', base({
  system: `sys ${marker}`,
  messages: [{ role: 'user', content: `q ${marker} tail` }, { role: 'user', content: marker }],
}))
add('marker-headers', base({ messages: [{ role: 'user', content: `q ${marker}` }] }), {
  inboundHeaders: { 'x-interaction-type': 'conversation-user', 'x-client-session-id': '' },
})
add('marker-headers-existing', base({ messages: [{ role: 'user', content: `q ${marker}` }] }), {
  inboundHeaders: { 'x-interaction-type': 'conversation-background', 'x-agent-task-id': 'client-task', 'x-session-id': 'root-session', 'x-interaction-id': 'iid', 'x-client-machine-id': 'machine', 'x-parent-agent-id': 'parent' },
})
add('marker-system-blocks', base({ system: [textBlock(marker), { type: 'text', text: 'keep' }] }))
add('marker-system-string-empty', base({ system: `  ${marker}  ` }))
add('marker-then-thinking', base({ messages: [{ role: 'assistant', content: [textBlock(`x ${marker}`), { type: 'thinking', thinking: 'Thinking...' }] }] }))
add('marker-user-blocks', base({ messages: [{ role: 'user', content: [textBlock(`a ${marker}`), textBlock('b')] }] }))
add('empties', base({
  system: [],
  messages: [
    { role: 'user', content: '' },
    { role: 'user', content: [] },
    { role: 'user', content: [textBlock('')] },
    { role: 'assistant', content: '' },
    { role: 'assistant', content: [] },
  ],
}))
add('sys-role-empty', base({
  messages: [
    { role: 'system', content: '' },
    { role: 'system', content: [] },
    { role: 'system', content: [textBlock('')] },
    { role: 'system', content: [textBlock('keep')] },
    { role: 'user', content: 'ok' },
  ],
}))
add('sys-role-tool-blocks', base({
  messages: [{ role: 'system', content: [{ type: 'tool_addition', tool: { type: 'advisor' } }, { type: 'tool_removal', tool: { type: 'advisor', name: 'a' } }, textBlock(`k ${marker}`)] }],
}))
add('searchflat', base({
  messages: [{
    role: 'user',
    content: [toolResult([textBlock('hello'), searchBlock, imageBlock, docBlock, toolRefBlock, textBlock(''), textBlock('world')])],
  }],
}), { acceptToolReference: true })
add('searchflat-nonmixed', base({
  messages: [{ role: 'user', content: [toolResult([searchBlock, searchBlock]), toolResult('plain')] }],
}))
add('searchflat-image-only', base({ messages: [{ role: 'user', content: [toolResult([imageBlock, searchBlock])] }] }))
add('searchflat-document-ref', base({
  messages: [{ role: 'user', content: [toolResult([searchBlock, { type: 'document', source: { type: 'url', url: 'https://example.test/doc' } }, { type: 'document', source: { type: 'content', content: [{ type: 'text', text: ' p1 ' }, { type: 'text', text: '  ' }, { type: 'text', text: 'p2' }] } }])] }],
}))
add('searchflat-document-file', base({
  messages: [{ role: 'user', content: [toolResult([searchBlock, { type: 'document', source: { type: 'base64', media_type: 'application/pdf', data: 'eA==' } }, { type: 'document', source: { type: 'file', file_id: 'file_1' } }])] }],
}))
add('searchflat-mcp', base({
  messages: [{ role: 'assistant', content: [{ type: 'mcp_tool_result', tool_use_id: 't', content: [textBlock('r'), searchBlock] }] }],
}))
add('citations', base({
  citations: [{ type: 'x' }],
  messages: [{ role: 'user', content: [{ ...textBlock('hi'), citations: [{ type: 'y' }] }] }],
}))
add('sampling', base({ temperature: 0.5, top_p: 0.9 }))
add('sampling-zero', base({ temperature: 0, top_p: 0 }))
add('sampling-null-top-p', base({ temperature: 0.5, top_p: 0 }))
add('top-p-only', base({ top_p: 0.5 }))
add('temperature-only', base({ temperature: 0.5 }))
add('clamp-above', base({ model: 'claude-opus-5.5', max_tokens: 64001 }))
add('clamp-equal', base({ model: 'claude-opus-5.5', max_tokens: 32000 }))
add('clamp-below', base({ model: 'claude-opus-5.5', max_tokens: 100 }))
add('clamp-no-limit', base({ model: 'claude-haiku-5.5', max_tokens: 99999 }))
add('vision', base({ messages: [{ role: 'user', content: [imageBlock, textBlock('describe')] }] }))
add('document-last', base({ messages: [{ role: 'user', content: [toolResult([textBlock('a'), docBlock])] }] }))
add('unknown-fields', base({ metadata: { user_id: 'u', extra: 1 }, custom_top: { x: 1 }, messages: [{ role: 'user', content: 'x', custom_msg: true }] }))
add('service-tier', base({ service_tier: 'standard_only' }))
add('tool-choice', base({ tools: [{ name: 't', description: 'd', input_schema: { type: 'object' } }, { type: 'web_search_20250305' }], tool_choice: { type: 'tool', name: 't' } }))
add('beta-header', base({ messages: [{ role: 'user', content: `q ${marker}` }] }), {
  inboundHeaders: { 'anthropic-beta': ' context-1m-2025, mid-conversation-system-2025-01-01 , beta-one ,, beta-two ,context-2k-x' },
})
add('beta-all-stripped', base(), { inboundHeaders: { 'anthropic-beta': 'context-1m-a, mid-conversation-system-2025-01-01, ,' } })
add('beta-kept-two', base(), { inboundHeaders: { 'anthropic-beta': 'beta-one,mid-conversation-system-x2025-01-01,context-1m-ok' } })
add('combo', base({
  model: 'claude-opus-5-5',
  citations: 'drop',
  temperature: 0.2,
  top_p: 0.8,
  max_tokens: 40000,
  system: [textBlock(`s ${marker}`), { type: 'text', text: 'keep', cache_control: { type: 'ephemeral', ttl: '1h' } }],
  messages: [
    { role: 'assistant', content: [{ type: 'thinking', thinking: 'Thinking...' }, textBlock('ok')] },
    { role: 'user', content: [toolResult([textBlock('hello'), searchBlock])], cache_control: { type: 'ephemeral', ttl: '2m' } },
  ],
  output_config: { format: { type: 'json_schema', schema: {}, name: 'n' } },
}))
// Legacy output_format fixtures (ghc-proxy forwards them untouched; ghcp upgrades).
add('legacy-alone', base({ output_format: { type: 'json_schema', schema: { type: 'object' } } }), { legacy: true })
add('legacy-with-effort', base({ output_format: { type: 'json_schema', schema: {} }, output_config: { effort: 'medium' } }), { legacy: true })
add('legacy-current-wins', base({ output_format: { type: 'json_schema', schema: { legacy: true } }, output_config: { effort: 'low', format: { type: 'json_schema', schema: { current: true } } } }), { legacy: true })
add('legacy-null', base({ output_format: null }), { legacy: true })
add('legacy-name-reduced', base({ output_format: { type: 'json_schema', schema: {}, name: 'legacy-label' } }), { legacy: true })

function countMixedSearch(payload) {
  let count = 0
  for (const message of payload.messages || []) {
    if (!Array.isArray(message.content)) continue
    if (message.role !== 'user' && message.role !== 'assistant') continue
    for (const block of message.content) {
      if (!block || typeof block !== 'object') continue
      if ((block.type !== 'tool_result' && block.type !== 'mcp_tool_result') || !Array.isArray(block.content)) continue
      const hasSearch = block.content.some((c) => c && c.type === 'search_result')
      const hasOther = block.content.some((c) => !c || c.type !== 'search_result')
      if (hasSearch && hasOther) count++
    }
  }
  return count
}

function transform(input, catalog, headersObj, legacy) {
  modelCache.cacheModels({ data: structuredClone(catalog) })
  const payload = structuredClone(input)
  const headers = new Headers()
  for (const [k, v] of Object.entries(headersObj)) headers.set(k, v)
  const beta = processAnthropicBetaHeader(headers.get('anthropic-beta'))
  const ctx = normalizeAnthropicRequestContext(payload, headers)
  const rw = rewriteModel(payload.model)
  payload.model = rw.model
  const model = modelCache.findById(payload.model)
  const effects = []
  if (legacy) {
    if (input.output_format === null) effects.push('lossy_field_ignored:output_format')
    else effects.push('deprecated_field_upgraded:output_format')
  }
  // Ghc-proxy oracle does not upgrade legacy output_format; for expected we keep sanitizer calls on the oracle shape.
  if (convertEnabledThinkingToAdaptive(payload, model)) effects.push('messages.thinking_adapted')
  const filtered = filterThinkingBlocksForNativeMessages(payload)
  if (filtered > 0) effects.push(`messages.thinking_blocks_filtered:${filtered}`)
  if (sanitizeOutputConfig(payload, model)) effects.push('messages.output_config_sanitized')
  if (reduceOutputFormatForNativeMessages(payload)) effects.push('messages.output_format_reduced')
  if (legacy && input.output_format && typeof input.output_format === 'object' && input.output_format.name !== undefined) {
    effects.push('messages.output_format_reduced')
  }
  if (sanitizeExclusiveSamplingParams(payload)) effects.push('messages.sampling_filtered')
  const cacheCount = sanitizeCacheControl(payload)
  if (cacheCount > 0) effects.push(`messages.cache_control_sanitized:${cacheCount}`)
  if (clampMessagesOutputTokens(payload, model)) effects.push('messages.output_tokens_lowered')
  const hadCitations = Object.prototype.hasOwnProperty.call(payload, 'citations')
  const flattenCount = countMixedSearch(payload)
  const sanitized = sanitizeNativeMessagesPayloadForCopilot(payload)
  if (hadCitations) effects.push('lossy_field_ignored:citations')
  if (flattenCount > 0) effects.push(`lossy_search_result_flattened:${flattenCount}`)
  const oracleBody = JSON.parse(JSON.stringify(sanitized))
  let expectedBody = oracleBody
  if (legacy) {
    expectedBody = structuredClone(oracleBody)
    const of = expectedBody.output_format
    delete expectedBody.output_format
    if (of && typeof of === 'object') {
      const existingFormat = expectedBody.output_config && typeof expectedBody.output_config === 'object' ? expectedBody.output_config.format : undefined
      if (existingFormat == null) {
        const clean = structuredClone(of)
        delete clean.name
        expectedBody.output_config = { ...(expectedBody.output_config || {}), format: clean }
      }
    }
  }
  const expectedHeaders = { 'X-Initiator': 'agent' }
  if (ctx.interactionType) expectedHeaders['X-Interaction-Type'] = ctx.interactionType
  if (ctx.agentTaskId) expectedHeaders['X-Agent-Task-Id'] = ctx.agentTaskId
  if (ctx.parentAgentTaskId) expectedHeaders['X-Parent-Agent-Id'] = ctx.parentAgentTaskId
  if (ctx.clientSessionId) expectedHeaders['X-Client-Session-Id'] = ctx.clientSessionId
  if (ctx.interactionId) expectedHeaders['X-Interaction-Id'] = ctx.interactionId
  if (ctx.clientMachineId) expectedHeaders['X-Client-Machine-Id'] = ctx.clientMachineId
  if (beta) expectedHeaders['anthropic-beta'] = beta
  return { oracleBody, expectedBody, effects: [...new Set(effects)], expectedHeaders, resolvedModel: payload.model }
}

function deepEqual(a, b) {
  return JSON.stringify(a) === JSON.stringify(b)
}
function diff(a, b, base = '') {
  if (deepEqual(a, b)) return []
  const isObj = (x) => x && typeof x === 'object' && !Array.isArray(x)
  if (isObj(a) && isObj(b)) {
    const patches = []
    for (const key of Object.keys(a)) {
      if (!(key in b)) patches.push({ op: 'remove', path: `${base}/${key}` })
      else patches.push(...diff(a[key], b[key], `${base}/${key}`))
    }
    for (const key of Object.keys(b)) {
      if (!(key in a)) patches.push({ op: 'add', path: `${base}/${key}`, value: b[key] })
    }
    return patches
  }
  return [{ op: 'replace', path: base, value: b }]
}

let count = 0
for (const [name, spec] of Object.entries(cases)) {
  const headers = spec.inboundHeaders || {}
  const catalog = spec.catalog || catalogA
  const { oracleBody, expectedBody, effects, expectedHeaders } = transform(spec.input, catalog, headers, Boolean(spec.legacy))
  const deltas = []
  const patch = diff(oracleBody, expectedBody)
  if (patch.length > 0) deltas.push({ id: 'legacy-upgrade', patch })
  fs.writeFileSync(path.join(dir, `${name}.in.json`), JSON.stringify(spec.input))
  fs.writeFileSync(path.join(dir, `${name}.oracle.json`), JSON.stringify(oracleBody))
  fs.writeFileSync(path.join(dir, `${name}.out.messages.json`), JSON.stringify(expectedBody))
  const meta = {
    inboundHeaders: headers,
    catalog,
    acceptToolReference: Boolean(spec.acceptToolReference),
    expectedHeaders,
    expectedEffects: effects,
    oracleStatus: 200,
    sources: ['src/routes/messages/strategy-registry.ts:96-137', 'src/routes/messages/strategies/native-messages.ts:28-125', 'src/core/capi/request-context.ts:70-79'],
    deltas,
  }
  fs.writeFileSync(path.join(dir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
  count++
}
console.log('wrote', count)
