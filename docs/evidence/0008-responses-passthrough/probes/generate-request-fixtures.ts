import crypto from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { configureUpstreamRequestQueue } from 'ghc-proxy/src/clients/factory.ts'
import { createServer } from 'ghc-proxy/src/server.ts'
import { authStore, configStore, modelCache, runtimeStore } from 'ghc-proxy/src/state/index.ts'

const root = process.env.GHCP_REPO_ROOT || process.cwd()
const dir = path.join(root, 'tests', 'Ghcp.CodecTests', 'Fixtures', 'CopilotResponsesWire')
fs.mkdirSync(dir, { recursive: true })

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
    supported_endpoints: ['/chat/completions', '/responses'],
    capabilities: { supports: {}, limits: { max_output_tokens: 32000 } },
  },
  {
    id: 'grok-4.5',
    vendor: 'xAI',
    name: 'Grok 4.5',
    supported_endpoints: ['/responses'],
    capabilities: { supports: { reasoning_effort: ['low', 'medium', 'high'] }, limits: {} },
  },
  {
    id: 'reasoner-a',
    vendor: 'Synthetic',
    name: 'Reasoner A',
    supported_endpoints: ['/responses'],
    capabilities: { supports: { reasoning_effort: ['low', 'medium', 'high'] }, limits: {} },
  },
  {
    id: 'chat-only',
    vendor: 'Synthetic',
    name: 'Chat Only',
    supported_endpoints: ['/chat/completions'],
    capabilities: { supports: {}, limits: {} },
  },
  {
    id: 'messages-only',
    vendor: 'Synthetic',
    name: 'Messages Only',
    supported_endpoints: ['/v1/messages'],
    capabilities: { supports: {}, limits: {} },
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
configureUpstreamRequestQueue({ maxRetries: 0 })

const marker = '__SUBAGENT_MARKER__{"agent_id":"agent-1","session_id":"sess-1"}'
const base = (extra = {}) => ({ model: 'gpt-4.1', input: [{ role: 'user', content: 'hi' }], ...extra })
const text = (body) => ({ type: 'input_text', text: body })
const message = (content, extra = {}) => ({ type: 'message', role: 'user', content, ...extra })

const annotationSchema = {
  type: 'object',
  $schema: 'http://json-schema.org/draft-07/schema#',
  $id: 'urn:test',
  id: 'top-id',
  title: 'Top',
  format: 'object',
  default: {},
  example: { a: 1 },
  examples: [{ a: 2 }],
  deprecated: true,
  readOnly: true,
  writeOnly: true,
  contentEncoding: 'utf-8',
  contentMediaType: 'application/json',
  properties: {
    title: { type: 'string', title: 'inner title', id: 'inner-id' },
    id: { type: 'string', format: 'uuid' },
    any: { anyOf: [{ type: 'string', default: 'x' }, { type: 'array', items: { type: 'number', title: 'n' } }] },
  },
  additionalProperties: { type: 'object', properties: { nested: { type: 'string', format: 'date' } } },
  required: ['title', 'id'],
}

const scopedInput = {
  type: 'object',
  title: 'root-title',
  properties: {
    title: { type: 'string', title: 'inner' },
    id: { type: 'string', id: 'inner-id' },
  },
  required: ['title', 'id'],
  $defs: { title: { type: 'string', title: 'def-title' } },
  definitions: { id: { type: 'number', format: 'int' } },
  patternProperties: { title: { type: 'string', default: 'd' } },
  dependentSchemas: { id: { type: 'object', examples: ['e'] } },
  enum: [{ title: 'kept' }],
  const: { default: 'kept' },
}

const scopedExpected = {
  type: 'object',
  properties: {
    title: { type: 'string' },
    id: { type: 'string' },
  },
  required: ['title', 'id'],
  $defs: { title: { type: 'string' } },
  definitions: { id: { type: 'number' } },
  patternProperties: { title: { type: 'string' } },
  dependentSchemas: { id: { type: 'object' } },
  enum: [{ title: 'kept' }],
  const: { default: 'kept' },
}

const cases = {}
const add = (name, payload, options = {}) => {
  cases[name] = { payload, ...options }
}

add('basic', base())
add('dash-model', base({ model: 'gpt-4-1' }))
add('schema-annotations', base({
  tools: [{ type: 'function', name: 'annotated', parameters: annotationSchema }],
}), { expectedEffects: ['responses.function_schema_normalized:1'] })
add('schema-scoped', base({
  tools: [{ type: 'function', name: 'scoped', parameters: scopedInput }],
}), {
  scopedParameters: scopedExpected,
  deltaIds: ['responses-schema-annotation-scope'],
  expectedEffects: ['responses.function_schema_normalized:1'],
})
add('schema-strict-null', base({
  tools: [{ type: 'function', name: 'strict-null', parameters: { type: 'object' }, strict: null }],
}), { expectedEffects: ['responses.function_schema_normalized:1'] })
add('schema-strict-true', base({
  tools: [{ type: 'function', name: 'strict-true', parameters: { type: 'object' }, strict: true }],
}))
add('schema-strict-false', base({
  tools: [{ type: 'function', name: 'strict-false', parameters: { type: 'object' }, strict: false }],
}))
add('schema-strict-absent', base({
  tools: [{ type: 'function', name: 'strict-absent', parameters: { type: 'object', title: 'drop' } }],
}))
add('schema-params-null', base({
  tools: [{ type: 'function', name: 'params-null', parameters: null }],
}))
add('apply-patch-on', base({
  tools: [{ type: 'custom', name: 'apply_patch', description: 'original description', format: { type: 'grammar', syntax: 'lark', definition: 'start: /.+/' } }],
}), { expectedEffects: ['responses.function_apply_patch:1'] })
add('apply-patch-off', base({
  tools: [{ type: 'custom', name: 'apply_patch', description: 'keep' }],
}), { applyPatch: false })
add('apply-patch-other-custom', base({
  tools: [
    { type: 'custom', name: 'apply_patch', description: 'shim' },
    { type: 'custom', name: 'other', description: 'kept', format: { type: 'text' } },
  ],
}), { expectedEffects: ['responses.function_apply_patch:1'] })
add('apply-patch-tool-choice', base({
  tools: [{ type: 'custom', name: 'apply_patch' }],
  tool_choice: { type: 'custom', name: 'apply_patch' },
}), { expectedEffects: ['responses.function_apply_patch:1'] })
add('builtin-tools', base({
  tools: [
    { type: 'web_search', filters: { allowed_domains: ['example.test'] }, search_context_size: 'high' },
    { type: 'web_search_preview', user_location: { type: 'approximate', city: 'X' } },
    { type: 'web_search_2025_08_26' },
    { type: 'x_search', allowed_x_handles: ['ghc'] },
    { type: 'file_search', vector_store_ids: ['vs'] },
    { type: 'code_interpreter', container: { type: 'auto' } },
    { type: 'image_generation' },
    { type: 'mcp', server_url: 'https://mcp.example.test', server_label: 'm' },
    { type: 'local_shell' },
    { type: 'shell', environment: { type: 'local' } },
    { type: 'computer_use_preview', display_width: 1, display_height: 1, environment: 'browser' },
    { type: 'apply_patch' },
  ],
}))
add('store-true', base({ store: true }), { expectedEffects: ['responses.store_disabled'] })
add('store-absent', base())
add('store-null', base({ store: null }), { expectedEffects: ['responses.store_disabled'] })
add('store-false', base({ store: false }))
add('filter-item-reference', base({ input: [{ type: 'item_reference', id: 'msg_1' }, { role: 'user', content: 'hi' }] }), {
  expectedEffects: ['responses.store_disabled', 'responses.input_items_filtered:1'],
})
add('filter-orphan-output', base({ input: [{ type: 'function_call_output', call_id: 'missing', output: 'x' }, { role: 'user', content: 'hi' }] }), {
  expectedEffects: ['responses.input_items_filtered:1'],
})
add('filter-before-call', base({ input: [
  { type: 'function_call_output', call_id: 'call_1', output: 'early' },
  { type: 'function_call', call_id: 'call_1', name: 'f', arguments: '{}' },
  { role: 'user', content: 'hi' },
] }))
add('filter-no-call-id', base({ input: [
  { type: 'function_call_output', output: 'no id' },
  { role: 'user', content: 'hi' },
] }))
add('filter-null-call-id', base({ input: [
  { type: 'function_call_output', call_id: null, output: 'null id' },
  { role: 'user', content: 'hi' },
] }))
add('filter-custom-orphan', base({ input: [
  { type: 'custom_tool_call_output', call_id: 'orphan', output: 'keep' },
  { role: 'user', content: 'hi' },
] }))
add('filter-only-reference', base({ input: [{ type: 'item_reference', id: 'msg_1' }] }), {
  expectedEffects: ['responses.input_items_filtered:1'],
})
add('remote-image-data', base({ input: [message([{ type: 'input_image', image_url: 'data:image/png;base64,aGk=' }])] }))
add('remote-image-file-id', base({ input: [message([{ type: 'input_image', image_url: null, file_id: 'file_1' }])] }))
add('remote-image-filtered-orphan', base({ input: [
  { type: 'function_call_output', call_id: 'missing', output: [{ type: 'input_image', image_url: 'https://example.test/a.png' }] },
  { role: 'user', content: 'hi' },
] }), { expectedEffects: ['responses.input_items_filtered:1'] })
add('remote-image-message', base({ input: [message([{ type: 'input_image', image_url: 'https://example.test/a.png' }])] }), { rejects: true })
add('remote-image-nested-output', base({ input: [
  { type: 'function_call', call_id: 'call_1', name: 'f', arguments: '{}' },
  { type: 'function_call_output', call_id: 'call_1', output: [{ type: 'input_image', image_url: 'https://example.test/output.png' }] },
] }), { rejects: true })
add('remote-image-unknown-item', base({ input: [
  { type: 'novel_item', nested: { content: [{ type: 'input_image', image_url: 'https://example.test/nested.png' }] } },
  { role: 'user', content: 'hi' },
] }), { rejects: true })
add('remote-image-upper-http', base({ input: [message([{ type: 'input_image', image_url: 'HTTP://example.test/upper.png' }])] }), { rejects: true })
add('remote-image-mixed-scheme', base({ input: [message([{ type: 'input_image', image_url: 'HtTpS://example.test/mixed.png' }])] }), { rejects: true })
add('unknown-model', base({ model: 'GPT-4.1' }), { rejects: true })
add('unknown-model-remote-image', base({ model: 'unknown-model', input: [message([{ type: 'input_image', image_url: 'https://example.test/unknown.png' }])] }), { rejects: true })
add('chat-only', base({ model: 'chat-only' }), { rejects: true })
add('messages-only', base({ model: 'messages-only' }), { rejects: true })
add('marker-instructions', base({ instructions: `do ${marker} things` }), { expectedEffects: ['responses.store_disabled'] })
add('marker-input-string', base({ input: `ask ${marker} now` }), { expectedEffects: ['responses.store_disabled'] })
add('marker-typed-message-string', base({ input: [message(`hello ${marker} tail`)] }), { expectedEffects: ['responses.store_disabled'] })
add('marker-typed-message-parts', base({ input: [message([text(`a ${marker}`), text('keep'), { type: 'input_image', image_url: 'data:image/png;base64,aGk=' }])] }), {
  expectedEffects: ['responses.store_disabled'],
})
add('marker-untyped-keeps', base({ input: [{ role: 'user', content: `hello ${marker}` }, { role: 'user', content: [{ ...text(`keep ${marker}`) }] }] }), {
  expectedEffects: ['responses.store_disabled'],
})
add('marker-empty-item-removed', base({ input: [
  message(marker),
  message(''),
  message([]),
  message([text(marker), text('')]),
  { role: 'user', content: 'keep' },
] }), { expectedEffects: ['responses.store_disabled'] })
add('marker-instructions-emptied', base({ instructions: marker }), { expectedEffects: ['responses.store_disabled'] })
add('marker-input-string-emptied', base({ input: `  ${marker}  ` }), { expectedEffects: ['responses.store_disabled'] })
add('phase-strip', base({ input: [
  message('a', { phase: 'commentary' }),
  { role: 'user', content: 'untyped', phase: 'final_answer' },
  { type: 'function_call', call_id: 'c', name: 'f', arguments: '{}', phase: 'commentary' },
] }), { expectedEffects: ['responses.store_disabled', 'responses.phase_filtered:2'] })
add('parameter-filter', base({ model: 'reasoner-a', temperature: 0.5, top_p: 0.9 }), {
  expectedEffects: ['responses.parameter_filter:2'],
})
add('parameter-filter-null', base({ model: 'grok-4.5', temperature: null, top_p: null }), {
  expectedEffects: ['responses.parameter_filter:2'],
})
add('parameter-keep-gpt', base({ model: 'gpt-4.1', temperature: 0.2, top_p: 0.7 }))
add('floor-low', base({ max_output_tokens: 1 }), { expectedEffects: ['responses.output_tokens_raised'] })
add('floor-zero', base({ max_output_tokens: 0 }), { expectedEffects: ['responses.output_tokens_raised'] })
add('floor-15', base({ max_output_tokens: 15 }), { expectedEffects: ['responses.output_tokens_raised'] })
add('floor-equal', base({ max_output_tokens: 16 }))
add('floor-huge', base({ max_output_tokens: 9007199254740991 }))
add('floor-null', base({ max_output_tokens: null }))
add('stream-null', base({ stream: null }))
add('stream-false', base({ stream: false }))
add('stream-true', base({ stream: true }))
add('effort-clamp-xhigh', base({ model: 'reasoner-a', reasoning: { effort: 'xhigh' } }), {
  expectedEffects: ['responses.reasoning_effort_lowered'],
})
add('effort-clamp-max', base({ model: 'grok-4.5', reasoning: { effort: 'max' } }), {
  expectedEffects: ['responses.reasoning_effort_lowered'],
})
add('effort-advertised', base({ model: 'reasoner-a', reasoning: { effort: 'low' } }))
add('effort-grok-none', base({ model: 'grok-4.5', reasoning: { effort: 'none' } }), {
  expectedEffects: ['responses.reasoning_effort_lowered'],
})
add('effort-grok-minimal', base({ model: 'grok-4.5', reasoning: { effort: 'minimal' } }))
add('effort-reasoner-none', base({ model: 'reasoner-a', reasoning: { effort: 'none' } }))
add('effort-null', base({ model: 'reasoner-a', reasoning: { effort: null, summary: 'auto' } }))
add('legacy-generate-summary-alone', base({ reasoning: { generate_summary: 'concise' } }), {
  legacyUpgrade: 'generate_summary',
  deltaIds: ['legacy-upgrade'],
  expectedEffects: ['deprecated_field_upgraded:reasoning.generate_summary'],
})
add('legacy-generate-summary-current-wins', base({ reasoning: { generate_summary: 'detailed', summary: 'auto' } }), {
  legacyUpgrade: 'current-wins',
  deltaIds: ['legacy-upgrade'],
  expectedEffects: ['deprecated_field_upgraded:reasoning.generate_summary'],
})
add('legacy-generate-summary-null', base({ reasoning: { generate_summary: null } }), {
  legacyUpgrade: 'generate-summary-null',
  deltaIds: ['legacy-upgrade'],
  expectedEffects: ['deprecated_field_upgraded:reasoning.generate_summary'],
})
add('legacy-prompt-cache-retention', base({ prompt_cache_retention: '24h' }), {
  removePromptCacheRetention: true,
  deltaIds: ['deprecated-dropped'],
  expectedEffects: ['lossy_field_ignored:prompt_cache_retention'],
})
add('legacy-max-tokens-forwarded', base({ max_tokens: 123 }))
add('headers-user', base(), { inboundHeaders: {} })
add('headers-interaction-user', base(), { inboundHeaders: { 'x-interaction-type': 'conversation-user', 'x-session-id': 'sess' } })
add('headers-interaction-agent', base(), { inboundHeaders: { 'x-interaction-type': 'conversation-agent', 'x-agent-task-id': 'task', 'x-parent-agent-id': 'parent', 'x-interaction-id': 'iid', 'x-client-machine-id': 'machine' } })
add('headers-infer-assistant', base({ input: [{ role: 'assistant', content: 'hi' }] }))
add('headers-infer-function-output', base({ input: [{ type: 'function_call_output', call_id: 'x', output: 'o' }] }))
add('headers-infer-system', base({ input: [{ type: 'message', role: 'system', content: 'hi' }] }))
add('headers-infer-developer', base({ input: [{ type: 'message', role: 'developer', content: 'hi' }] }))
add('headers-infer-user-item-reference', base({ input: [
  { type: 'message', role: 'user', content: 'hi' },
  { type: 'item_reference', id: 'msg_1' },
] }))
add('headers-infer-empty-input', base({ input: [] }))
add('headers-marker-overrides', base({ input: [message(`x ${marker}`)] }), {
  inboundHeaders: { 'x-interaction-type': 'conversation-user', 'x-session-id': '' },
})
add('headers-vision-message', base({ input: [message([{ type: 'input_image', image_url: 'data:image/png;base64,aGk=' }])] }))
add('headers-vision-output-ignored', base({ input: [
  { type: 'function_call', call_id: 'c', name: 'f', arguments: '{}' },
  { type: 'function_call_output', call_id: 'c', output: [{ type: 'input_image', image_url: 'data:image/png;base64,aGk=' }] },
] }))
add('combo-shaping', base({
  model: 'gpt-4-1',
  store: true,
  instructions: `sys ${marker}`,
  input: [
    { type: 'item_reference', id: 'msg_1' },
    message([text(`hello ${marker}`), text(''), { type: 'input_image', image_url: 'data:image/png;base64,aGk=' }], { phase: 'commentary' }),
    { type: 'function_call_output', call_id: 'orphan', output: 'drop' },
    { role: 'user', content: 'last' },
  ],
  tools: [{ type: 'custom', name: 'apply_patch' }, { type: 'function', name: 'f', parameters: { type: 'object', title: 'x' }, strict: null }],
  max_output_tokens: 4,
  stream: null,
  reasoning: { effort: 'high' },
}), {
  expectedEffects: [
    'deprecated_field_upgraded:reasoning.generate_summary',
  ].slice(0, 0).concat([
    'responses.store_disabled',
    'responses.input_items_filtered:1',
    'responses.function_apply_patch:1',
    'responses.function_schema_normalized:1',
    'responses.phase_filtered:1',
    'responses.output_tokens_raised',
  ]),
})
add('unknown-fields', base({ custom_top: { x: 1 }, metadata: { a: 'b' }, service_tier: 'auto', include: ['reasoning.encrypted_content'], text: { format: { type: 'json_schema', name: 's', schema: { title: 'keep' } } } }))
add('input-text-image-file', base({ input: [message([
  text('t'),
  { type: 'input_image', file_id: 'f' },
  { type: 'input_file', file_id: 'file', filename: 'a.txt' },
])] }))
add('input-function-output-string', base({ input: [{ type: 'function_call_output', call_id: null, output: 'out' }] }))
add('input-reasoning-compaction', base({ input: [{ type: 'reasoning', summary: [{ type: 'summary_text', text: 's' }] }, { type: 'compaction', id: 'c', encrypted_content: 'e' }] }))
add('ghc-search-web', {
  model: 'gpt-4.1',
  input: [{ role: 'user', content: 'what is the current stable .NET SDK version' }],
  tools: [{
    type: 'web_search',
    filters: { allowed_domains: ['dotnet.microsoft.com'] },
    search_context_size: 'high',
    user_location: { type: 'approximate', country: 'US' },
  }],
  tool_choice: 'auto',
  reasoning: { effort: 'high' },
  max_output_tokens: 2048,
  store: false,
})
add('ghc-search-x', {
  model: 'grok-4.5',
  input: [{ role: 'user', content: 'what shipped this month (X handles: @dotnet)' }],
  tools: [{
    type: 'x_search',
    allowed_x_handles: ['dotnet'],
    excluded_x_handles: ['spam'],
    from_date: '2026-08-01',
    to_date: '2026-08-31',
  }],
  tool_choice: 'auto',
  reasoning: { effort: 'medium' },
  max_output_tokens: 2048,
  store: false,
})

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

function effectListFromSnapshot(capturedEffects, extra) {
  const effects = []
  if (capturedEffects && capturedEffects.length > 0) {
    for (const { id, count } of capturedEffects) {
      if (id === 'responses.input_items_filtered' || id === 'responses.phase_filtered' || id === 'responses.parameter_filter' || id === 'responses.function_apply_patch' || id === 'responses.function_schema_normalized') {
        effects.push(`${id}:${count}`)
      } else if (id.startsWith('responses.')) {
        effects.push(id)
      }
    }
  }
  const baseIds = new Set(effects.map((effect) => effect.split(':')[0]))
  for (const item of extra || []) {
    if (!baseIds.has(item.split(':')[0])) effects.push(item)
  }
  return [...new Set(effects)]
}

function diffOps(a, b, pointer = '') {
  const ops = []
  if (a === b) return ops
  if (typeof a !== typeof b || a === null || b === null || Array.isArray(a) !== Array.isArray(b) || typeof a !== 'object' || typeof b !== 'object') {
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

async function runCase(name, spec) {
  runtimeStore.requests.reset()
  modelCache.cacheModels({ data: structuredClone(catalog) })
  if (spec.reasoningEfforts) {
    // model catalog already carries the advertised lists
  }
  const payload = structuredClone(spec.payload)
  let captured = null
  let capturedEffects = null
  let stubResponse = null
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
    if (payload.stream === true) {
      stubResponse = new Response('event: response.completed\ndata: {"type":"response.completed","response":{"id":"resp_fixture","status":"completed"}}\n\n', {
        status: 200,
        headers: { 'content-type': 'text/event-stream' },
      })
    } else {
      stubResponse = new Response('{"id":"resp_fixture","object":"response","status":"completed","output":[]}', {
        status: 200,
        headers: { 'content-type': 'application/json' },
      })
    }
    return stubResponse
  }
  const originalPatch = configStore.isFunctionApplyPatchEnabled
  const applyPatch = spec.applyPatch ?? true
  if (!applyPatch) configStore.isFunctionApplyPatchEnabled = () => false
  const app = createServer({ logRequests: false })
  const headers = { 'content-type': 'application/json', ...(spec.inboundHeaders || {}) }
  let response
  let responseText
  try {
    response = await app.handle(new Request('http://localhost/responses', {
      method: 'POST',
      headers,
      body: JSON.stringify(payload),
    }))
    responseText = await response.text()
  } finally {
    configStore.isFunctionApplyPatchEnabled = originalPatch
    globalThis.fetch = undefined
  }
  if (spec.rejects === true) {
    if (response.status !== 400) throw new Error(`rejected case ${name} status ${response.status}`)
    if (captured) throw new Error(`rejected case ${name} unexpectedly called upstream`)
    const oracle = JSON.parse(responseText)
    const dirRel = path.join('tests', 'Ghcp.CodecTests', 'Fixtures', 'CopilotResponsesWire')
    const meta = {
      inboundHeaders: spec.inboundHeaders || {},
      catalog,
      applyPatch,
      source: 'createServer POST /responses with stubbed fetch',
      sources: [
        'src/routes/responses/handler.ts:57-125,172-361',
        'src/transform/parameter-filter.ts:16-32,57-130,192-222,239-324',
      ],
      oracleStatus: response.status,
      deltas: [],
    }
    emit(path.join(dirRel, `${name}.in.json`), JSON.stringify(payload, null, 2) + '\n')
    emit(path.join(dirRel, `${name}.oracle.json`), JSON.stringify(oracle, null, 2) + '\n')
    emit(path.join(dirRel, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
    return
  }
  if (!captured) throw new Error(`no upstream request captured for ${name}`)
  if (response.status !== 200) throw new Error(`case ${name} status ${response.status}`)
  const oracle = JSON.parse(captured.body)
  let expected = structuredClone(oracle)
  const deltas = []
  if (spec.scopedParameters) {
    expected.tools[0].parameters = spec.scopedParameters
  }
  if (spec.legacyUpgrade) {
    const r = expected.reasoning
    if (spec.legacyUpgrade === 'current-wins') {
      delete r.generate_summary
    } else {
      const value = r.generate_summary
      delete r.generate_summary
      r.summary = value
    }
  }
  if (spec.removePromptCacheRetention) {
    delete expected.prompt_cache_retention
  }
  if (spec.deltaIds && spec.deltaIds.length > 0) {
    deltas.push({ id: spec.deltaIds[0], patch: diffOps(oracle, expected) })
  }
  const meta = {
    inboundHeaders: spec.inboundHeaders || {},
    catalog,
    applyPatch,
    expectedHeaders: extractPlanHeaders(captured.headers),
    expectedEffects: effectListFromSnapshot(capturedEffects, spec.expectedEffects),
    source: 'createServer POST /responses with stubbed fetch',
    sources: [
      'src/routes/responses/handler.ts:57-125,172-361',
      'src/routes/responses/strategy.ts:20-114',
      'src/transform/responses-upstream.ts:33-88',
      'src/transform/responses-input.ts:25-47',
      'src/transform/parameter-filter.ts:16-32,57-130,192-222,239-324',
      'src/core/capi/subagent-marker.ts:252-343',
      'src/transform/context-management.ts:23-36,112-131',
    ],
    oracleStatus: 200,
    deltas,
  }
  const dirRel = path.join('tests', 'Ghcp.CodecTests', 'Fixtures', 'CopilotResponsesWire')
  emit(path.join(dirRel, `${name}.in.json`), JSON.stringify(payload, null, 2) + '\n')
  emit(path.join(dirRel, `${name}.oracle.json`), JSON.stringify(oracle, null, 2) + '\n')
  emit(path.join(dirRel, `${name}.out.responses.json`), JSON.stringify(expected, null, 2) + '\n')
  emit(path.join(dirRel, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
}

for (const [name, spec] of Object.entries(cases)) {
  await runCase(name, spec)
}
