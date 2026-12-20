import { oracle, requestFixtures } from './oracle-run'
import { baseline, chat, chatTokenPatch, replacement, requestTable, row, serverHarness, format } from './reference-server'
import type { MatrixRow } from './reference-server'

const run = oracle(import.meta.url)
// Select the configurable checkout only after entering the oracle scratch directory.
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))

const text = (value: string, extra: object = {}) => ({ type: 'text', text: value, ...extra })
const result = (content: unknown, extra: object = {}) => ({ type: 'tool_result', tool_use_id: 'call-1', content, ...extra })
const user = (...content: object[]) => ({ role: 'user', content })
const assistant = (...content: object[]) => ({ role: 'assistant', content })
const tool = (input_schema: object = { type: 'object' }, extra: object = {}) => ({ name: 'lookup', description: 'fixture lookup', input_schema, ...extra })
const call = (input: unknown, extra: object = {}) => ({ type: 'tool_use', id: 'call-1', name: 'lookup', input, ...extra })
const system = (...content: object[]) => ({ role: 'system', content })
const image = { type: 'image', source: { type: 'base64', media_type: 'image/png', data: 'iVBORw0KGgo=' } }
const search = (content = [text(' first '), text(' '), text(' last ')]) => ({ type: 'search_result', source: 'fixture-source', title: 'fixture-title', content })
const document = (source: object) => ({ type: 'document', source })
const cache = { cache_control: { type: 'ephemeral', ttl: '5m' } }
const marker = '__SUBAGENT_MARKER__{"session_id":"fixture-session","agent_id":"fixture-agent"}'
const legacy = { output_format: format }
const serverResult = (content: unknown) => ({ type: 'advisor_tool_result', tool_use_id: 'call-1', content })
const ignored = (path: string) => `lossy_field_ignored:${path}`

type CaseOptions = {
  matrixRow?: MatrixRow, effects?: Record<string, number>, requestHeaders?: Record<string, string>,
  acceptToolReference?: boolean, status?: number, legacy?: boolean, raw?: string,
  rawNumbers?: { id: string, path: string, value: string, expectedBefore: string, expectedAfter: string }[],
}
const cases: { name: string, body: object, options: CaseOptions }[] = []
function add(name: string, body: object, options: CaseOptions = {}) { cases.push({ name, body: { ...baseline, ...body }, options }) }
function matrix(name: string, feature: string, body: object, effect?: string) {
  add(name, body, { matrixRow: row(requestTable, feature, effect ? 'Lossy' : 'Exact'), effects: effect ? { [effect]: 1 } : {} })
}

matrix('system-text', 'System text', { system: 'instruction' })
matrix('user-text', 'User text', { messages: [user(text('first'), text('second'))] })
matrix('user-image', 'User image', { messages: [user(image, text('caption'))] })
matrix('tool-result-turn-split', 'User tool_result', { messages: [user(text('before'), result('tool output'), text('after'))] })
matrix('tool-result-is-error', 'tool_result.is_error', { messages: [user(result('tool error', { is_error: true }))] }, 'lossy_tool_result_error_flag_dropped')
matrix('user-search-result', 'User search_result', { messages: [user(search())] }, 'lossy_search_result_flattened')
matrix('user-document', 'User document', { messages: [user(document({ type: 'url', url: 'https://example.invalid/document' }))] }, 'lossy_document_flattened')
matrix('tool-result-search-result', 'tool_result search_result content', { messages: [user(result([search()]))] }, 'lossy_search_result_flattened')
add('tool-result-tool-reference', { messages: [user(result([{ type: 'tool_reference', tool_name: 'lookup' }]))] }, { matrixRow: row(requestTable, 'tool_result tool_reference content', 'Lossy'), effects: { lossy_tool_reference_flattened: 1 }, acceptToolReference: true })
matrix('tool-result-document', 'tool_result document content', { messages: [user(result([document({ type: 'text', data: ' inline ' })]))] }, 'lossy_document_flattened')
matrix('system-tool-addition', 'System tool_addition', { messages: [system({ type: 'tool_addition', tool: { type: 'custom', name: 'lookup' } }), ...baseline.messages], tools: [tool()] }, ignored('messages[*].content[*].tool_addition'))
matrix('system-tool-removal', 'System tool_removal', { messages: [system({ type: 'tool_removal', tool: { type: 'mcp', server_name: 'fixture', name: 'lookup' } }), ...baseline.messages] }, 'lossy_system_tool_removal_flattened')
matrix('assistant-text', 'Assistant text', { messages: [...baseline.messages, assistant(text('reply'))] })
matrix('assistant-tool-use', 'Assistant tool_use', { messages: [...baseline.messages, assistant(call({ query: 'hello' }))] })
matrix('assistant-server-tool-result', 'Assistant server tool result (for example advisor_tool_result)', { messages: [assistant(call({ query: 'hello' }, { type: 'server_tool_use' }), serverResult({ b: 1, 2: 2, 1: 3 }))] }, 'lossy_server_tool_result_stringified')
matrix('assistant-thinking-history', 'Assistant thinking history', { messages: [assistant({ type: 'thinking', thinking: 'hidden', signature: 'fixture' }, text('reply'))] }, 'lossy_thinking_omitted_from_prompt')
matrix('assistant-interleaving', 'Assistant text/tool_use/text interleaving', { messages: [assistant(text('before'), call({}), text('after'))] }, 'lossy_interleaving_flattened')
matrix('thinking-enabled', 'thinking.enabled', { thinking: { type: 'enabled', budget_tokens: 8000 } })
matrix('thinking-adaptive', 'thinking.adaptive', { thinking: { type: 'adaptive' } }, 'lossy_adaptive_budget_synthesized')
add('thinking-disabled', { thinking: { type: 'disabled' }, output_config: { effort: 'max' } }, { matrixRow: row(requestTable, 'thinking.disabled'), effects: { [ignored('output_config.effort')]: 1 } })
matrix('effort-max-overrides-budget', 'output_config.effort', { thinking: { type: 'enabled', budget_tokens: 4000 }, output_config: { effort: 'max' } })
matrix('top-k', 'top_k', { top_k: 23 })
matrix('function-tools', 'Function tools', { tools: [tool({ type: 'object', properties: { query: { type: 'string' } }, additionalProperties: false })] })
add('service-tier', { service_tier: 'auto' }, { status: 400, matrixRow: row(requestTable, 'service_tier', 'Unsupported') })
add('built-in', { tools: [{ type: 'web_search_20250305', name: 'web_search' }] }, { status: 400, matrixRow: row(requestTable, 'Anthropic built-ins and client toolsets', 'Unsupported') })
add('toolset-with-schema', { tools: [{ type: 'browser_toolset_20260801', name: 'browser', input_schema: { type: 'object' } }] }, { status: 400 })
add('tool-addition-definition', { messages: [system({ type: 'tool_addition', tool: { type: 'custom', name: 'lookup' }, definition: tool() }), ...baseline.messages] }, { status: 400 })
add('format-before-tier', { output_config: { format }, service_tier: 'standard_only', tools: [{ type: 'web_search_20250305' }] }, { status: 400 })
add('tier-before-tool', { service_tier: 'standard_only', tools: [{ type: 'web_search_20250305' }] }, { status: 400 })
add('legacy-format', legacy, { legacy: true })
add('zero-limit-and-sampling', { max_tokens: 0, temperature: 0.6, top_p: 0.9, stop_sequences: ['stop', 'halt'] })
add('metadata-user-and-ignored', { metadata: { user_id: 'fixture-user', ignored: 'unused' } }, { effects: { [ignored('metadata.ignored')]: 1 } })
add('unknown-fields', { context_management: { edits: [] }, container: 'fixture', mcp_servers: [], citations: [], output_config: { future: true } }, { effects: { [ignored('context_management')]: 1, [ignored('container')]: 1, [ignored('mcp_servers')]: 1, [ignored('citations')]: 1, [ignored('output_config.future')]: 1 } })
add('cache-and-citations', { system: [text('first system', cache), text('second system')], tools: [tool(undefined, cache), { ...tool(), name: 'second' }], messages: [system(text('late system')), assistant(text('reply')), user(text('question', { ...cache, citations: [] }))] }, { effects: { [ignored('system[*].cache_control')]: 1, [ignored('tools[*].cache_control')]: 1, [ignored('messages[*].content[*].cache_control')]: 1, [ignored('messages[*].content[*].citations')]: 1 } })
add('empty-assistant-content', { messages: [assistant({ type: 'redacted_thinking', data: 'fixture' })] }, { effects: { lossy_thinking_omitted_from_prompt: 1 } })
add('mcp-tool-use', { messages: [assistant(call({ q: 1 }, { type: 'mcp_tool_use', server_name: 'fixture' }))] }, { effects: { [ignored('messages[*].content[*].server_name')]: 1 } })
add('tool-result-image-vision', { messages: [user(result([image]))] })
add('document-reference', { messages: [user(result([document({ type: 'file', file_id: 'fixture-file' })]))] }, { effects: { lossy_document_flattened: 1 } })
add('document-empty-source', { messages: [user(document({ type: '' })), user(document({})), user(result([document({ type: 'file', url: '', file_id: 'fixture-file' })]))] }, { effects: { lossy_document_flattened: 3 } })
add('search-empty-after-trim', { messages: [user(search([text(' ')]))] }, { effects: { lossy_search_result_flattened: 1 } })
add('marker-system', { system: `${marker}\nwork` }, { requestHeaders: { 'x-session-id': 'root-session' } })
add('interaction-override', { messages: [assistant(text('prior')), ...baseline.messages] }, { requestHeaders: { 'x-interaction-type': 'conversation-user', 'x-interaction-id': 'fixture-interaction', 'x-agent-task-id': 'agent', 'x-parent-agent-id': 'parent', 'x-client-session-id': 'session', 'x-client-machine-id': 'machine', 'anthropic-beta': 'fixture-beta', 'anthropic-version': 'fixture-version' } })
add('conversation-text-escapes', { messages: [user(text('café \uD800 \ud83d\ude80 " \\ \u0001 \u2028\u2029'))] })
add('stream-options', { stream: true })
add('optional-empty-controls', { stream: false, tools: [], stop_sequences: [] })
add('type-last-mcp-result', { messages: [user({ tool_use_id: 'call-1', content: [image, text('result')], type: 'mcp_tool_result' })] })
add('type-last-server-result', { messages: [user({ tool_use_id: 'call-1', content: [image, text('structured result')], type: 'advisor_tool_result' })] }, { effects: { lossy_server_tool_result_stringified: 1 } })
for (const choice of ['auto', 'none', 'any', 'tool'])
  add(`tool-choice-${choice}`, { tools: [tool()], tool_choice: { type: choice, ...(choice === 'tool' ? { name: 'lookup', disable_parallel_tool_use: true } : {}) } }, { effects: choice === 'tool' ? { [ignored('tool_choice.disable_parallel_tool_use')]: 1 } : {} })
for (const budget_tokens of [8001, 24000, 24001])
  add(`thinking-budget-${budget_tokens}`, { thinking: { type: 'enabled', budget_tokens } })
add('thinking-non-claude', { model: 'gpt-4.1', thinking: { type: 'enabled', budget_tokens: 24001 } }, { effects: { [ignored('thinking.budget_tokens')]: 1 } })
add('adaptive-non-claude', { model: 'gpt-4.1', thinking: { type: 'adaptive' } }, { effects: { lossy_adaptive_budget_synthesized: 1 } })
add('effort-without-thinking', { output_config: { effort: 'xhigh' } })
const rawArguments = '{"b":1.0,"2":2,"1":3,"01":4,"zero":-0,"exp":1E2,"sub":5e-7,"huge":1.5e300,"round":12345678901234567,"surrogate":"\\ud800","separators":"\u2028\u2029"}'
const argumentCase = { ...baseline, messages: [assistant(call({}))] }
const rawArgumentCase = JSON.stringify(argumentCase).replace('"input":{}', `"input":${rawArguments}`)
add('tool-arguments-js-serialization', {}, { raw: rawArgumentCase })
add('tool-input-proto-key', {}, {
  raw: '{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"assistant","content":[{"type":"tool_use","id":"call-1","name":"lookup","input":{"__proto__":{"poison":true},"a":1,"nested":{"__proto__":{"keep":true},"b":2}}}]}],"tools":[{"name":"lookup","input_schema":{"type":"object","__proto__":{"poison":true},"properties":{"q":{"type":"string"}}}}]}',
})
const surrogateToken = `"${String.fromCharCode(92)}ud800"`
add('tool-input-surrogate-key', {}, {
  raw: `{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"assistant","content":[{"type":"tool_use","id":"call-1","name":"lookup","input":{${surrogateToken}:1}}]}],"tools":[{"name":"lookup","input_schema":{"type":"object",${surrogateToken}:2}}]}`,
})
add('tool-input-surrogate-proto-key', {}, {
  raw: `{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"assistant","content":[{"type":"tool_use","id":"call-1","name":"lookup","input":{${surrogateToken}:1,"__proto__":{"poison":true},"a":2}}]}],"tools":[{"name":"lookup","input_schema":{"type":"object","__proto__":{"poison":true},${surrogateToken}:3,"properties":{"q":{"type":"string"}}}}]}`,
})
add('tool-schema-precision', {}, {
  raw: '{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"user","content":"hello"}],"tools":[{"name":"lookup","description":"fixture lookup","input_schema":{"type":"object","properties":{"limit":{"type":"integer","maximum":9007199254740993},"factor":{"multipleOf":1e2}}}}]}',
  rawNumbers: [{
    id: 'messages-schema-precision',
    path: '/tools/0/function/parameters/properties/limit/maximum',
    value: '9007199254740993',
    expectedBefore: '"maximum": 9007199254740992',
    expectedAfter: '"maximum": 9007199254740993',
  }],
})
for (const depth of [15, 16, 17, 31, 32, 33, 63, 64, 65]) {
  for (const shape of ['object', 'array', 'alternate-object', 'alternate-array']) {
    let node: unknown = 'leaf'
    for (let index = depth - 1; index >= 0; index--) {
      const isArray = shape === 'array' || (shape === 'alternate-object' && index % 2 === 1) || (shape === 'alternate-array' && index % 2 === 0)
      node = isArray ? [node] : { nested: node }
    }
    add(`depth-${depth}-${shape}`, { tools: [tool({ type: 'object', fixture: node })], messages: [assistant(call({ fixture: node })), user(serverResult(node))] }, { effects: { lossy_server_tool_result_stringified: 1 } })
  }
}

const headerNames = ['x-initiator', 'x-interaction-type', 'x-interaction-id', 'x-agent-task-id', 'x-parent-agent-id', 'x-client-session-id', 'x-client-machine-id', 'copilot-vision-request', 'editor-version', 'anthropic-beta', 'anthropic-version']
for (const { name, body, options } of cases) {
  const input = options.raw ?? JSON.stringify(body)
  const requestHeaders = options.requestHeaders ?? {}
  const outcome = await exchange(input, { headers: requestHeaders, acceptToolReference: options.acceptToolReference })
  const dispatch = outcome.dispatches[0]
  if (options.status === 400 ? (outcome.status !== 400 || dispatch) : dispatch?.path !== chat)
    throw new Error(`${name}: unexpected result ${outcome.status} ${outcome.body} ${dispatch?.path}`)
  const oracleBody = JSON.parse(dispatch?.body ?? outcome.body)
  const upgraded = options.legacy ? await exchange({ ...baseline, output_config: { format } }) : undefined
  const base = `${requestFixtures}/${name}`
  const bodyPatch = dispatch && !upgraded ? chatTokenPatch(oracleBody) : undefined
  const rawNumbers = options.rawNumbers ?? []
  const rawDeltas = rawNumbers.map((entry, index) => ({
    id: entry.id,
    patch: [{ op: 'replace' as const, path: entry.path, value: `@@RAW_NUMBER_${index}@@` }],
  }))
  const deltas = [
    ...(upgraded ? [replacement('legacy-upgrade', JSON.parse(upgraded.body))] : bodyPatch?.deltas ?? []),
    ...rawDeltas,
  ]
  const upstreamHeaders = Object.fromEntries(headerNames.map(key => {
    const value = dispatch?.headers.get(key) ?? null
    return [key, value !== null && ((key === 'x-interaction-id' && !requestHeaders[key]) || key === 'editor-version') ? '<present>' : value]
  }))
  run.write(`${base}.in.json`, `${input}\n`)
  run.json(`${base}.oracle.json`, oracleBody)
  if (bodyPatch) {
    let expected = JSON.stringify(bodyPatch.expected, null, 2) + '\n'
    for (const entry of rawNumbers) expected = expected.replace(entry.expectedBefore, entry.expectedAfter)
    run.write(`${base}.out.chat.json`, expected)
  }
  let meta = JSON.stringify({
    oracleStatus: outcome.status, expectedStatus: upgraded?.status ?? outcome.status, upstreamCalls: upgraded ? 0 : outcome.dispatches.length,
    matrixRow: options.matrixRow, deltas, effects: options.effects ?? {}, requestHeaders, upstreamHeaders,
    ...(options.acceptToolReference ? { acceptToolReference: true } : {}),
  }, null, 2) + '\n'
  for (const [index, entry] of rawNumbers.entries()) {
    meta = meta.replace(JSON.stringify(`@@RAW_NUMBER_${index}@@`), entry.value)
  }
  run.write(`${base}.meta.json`, meta)
}
run.finish()
