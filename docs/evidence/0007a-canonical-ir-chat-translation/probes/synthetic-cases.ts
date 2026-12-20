import { baseline, format } from './reference-server'

export const tinyPng = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a0isAAAAASUVORK5CYII='
const text = (value: string) => ({ type: 'text', text: value })
const image = { type: 'image', source: { type: 'base64', media_type: 'image/png', data: tinyPng } }
const result = (content: unknown, extra: object = {}) => ({ type: 'tool_result', tool_use_id: 'call-1', content, ...extra })
const call = (type = 'tool_use', extra: object = {}) => ({ type, id: 'call-1', name: 'lookup', input: { query: 'fixture' }, ...extra })
const search = { type: 'search_result', source: 'fixture-source', title: 'fixture-title', content: [text(' result ')] }
const document = { type: 'document', source: { type: 'text', data: ' synthetic document ' } }
const reference = { type: 'tool_reference', tool_name: 'lookup' }
const removal = { type: 'tool_removal', tool: { type: 'mcp', server_name: 'synthetic', name: 'lookup' } }
const addition = { ...removal, type: 'tool_addition' }
const server_result = { type: 'advisor_tool_result', tool_use_id: 'call-1', content: { result: 3 } }
const mcp_result = { type: 'mcp_tool_result', tool_use_id: 'call-1', content: 'synthetic result' }
const thinking = { type: 'thinking', thinking: 'deliberate', signature: 'fixture' }
const redacted = { type: 'redacted_thinking', data: 'fixture' }
const user = (...content: object[]) => ({ role: 'user', content })
const assistant = (...content: object[]) => ({ role: 'assistant', content })
const system = (...content: object[]) => ({ role: 'system', content })
const fn = { name: 'lookup', description: 'fixture function', input_schema: { type: 'object' } }
const cached = (block: object) => ({ ...block, cache_control: { type: 'ephemeral' } })
const ignore = (path: string) => `lossy_field_ignored:${path}`
const marker = '__SUBAGENT_MARKER__{"session_id":"fixture-session","agent_id":"fixture-agent"}'

type SyntheticCase = { body: object, effects: Record<string, number>, opts?: { acceptToolReference?: boolean, legacy?: boolean, error?: string } }
function specimen(body: object, effects: SyntheticCase['effects'] = {}, opts?: SyntheticCase['opts']): SyntheticCase {
  return { body: { ...baseline, ...body }, effects, opts }
}
const conversation = (...messages: object[]) => ({ messages })

export const syntheticCases: Record<string, SyntheticCase> = {
  'marker-system': specimen({ system: `${marker}\nFixture` }),
  'marker-reminder': specimen(conversation(user(text(`<system-reminder>${marker}</system-reminder>\nQuestion`)))),
  'marker-assistant': specimen(conversation(assistant(text(`${marker}\nPrior answer`)), user(text('continue')))),
  'marker-only-block': specimen(conversation(user(text(marker), text('after')))),
  'compact-summary': specimen(conversation(user(text('The prior conversation was compacted.'), text('Resume with the latest step.')))),
  'search-result': specimen(conversation(user(search)), { lossy_search_result_flattened: 1 }),
  'document': specimen(conversation(user(document)), { lossy_document_flattened: 1 }),
  'tool-result-document': specimen(conversation(user(result([document]))), { lossy_document_flattened: 1 }),
  'tool-reference': specimen(conversation(user(result([reference]))), { lossy_tool_reference_flattened: 1 }, { acceptToolReference: true }),
  'mcp-history': specimen(conversation(assistant(call('mcp_tool_use', { server_name: 'synthetic' }), mcp_result)), { [ignore('messages[*].content[*].server_name')]: 1 }),
  'server-tool-history': specimen(conversation(assistant(call('server_tool_use'), server_result)), { lossy_server_tool_result_stringified: 1 }),
  'service-tier': specimen({ service_tier: 'standard_only' }, {}, { error: 'unsupported_service_tier' }),
  'built-in-tool': specimen({ tools: [{ type: 'web_search_20250305', name: 'web_search' }] }, {}, { error: 'unsupported_server_tool' }),
  'client-toolset': specimen({ tools: [{ type: 'browser_toolset_20260801' }] }, {}, { error: 'unsupported_server_tool' }),
  'tool-addition': specimen({ ...conversation(system(addition), user(text('continue'))), tools: [fn] }, { [ignore('messages[*].content[*].tool_addition')]: 1 }),
  'tool-addition-definition': specimen(conversation(system({ ...addition, definition: fn })), {}, { error: 'unsupported_tool_addition_definition' }),
  'tool-removal': specimen(conversation(system(removal)), { lossy_system_tool_removal_flattened: 1 }),
  'context-management': specimen({ context_management: { edits: [{ type: 'fixture' }] } }, { [ignore('context_management')]: 1 }),
  'container': specimen({ container: 'fixture-container' }, { [ignore('container')]: 1 }),
  'mcp-servers': specimen({ mcp_servers: [{ name: 'synthetic', type: 'url', url: 'https://example.invalid/mcp' }] }, { [ignore('mcp_servers')]: 1 }),
  'legacy-output-format': specimen({ output_format: format }, {}, { legacy: true, error: 'unsupported_output_config_format' }),
  'metadata-user-id': specimen({ metadata: { user_id: 'synthetic-user' } }),
  'positive-top-k': specimen({ top_k: 23 }),
  'disable-parallel': specimen({ tools: [fn], tool_choice: { type: 'auto', disable_parallel_tool_use: true } }, { [ignore('tool_choice.disable_parallel_tool_use')]: 1 }),
  'tool-result-error': specimen(conversation(user(text('before'), result('wire error', { is_error: true }), text('after'))), { lossy_tool_result_error_flag_dropped: 1 }),
  'cache-control-system': specimen({ system: [cached(text('one')), cached(text('two'))], ...conversation(system(cached(text('three')), cached(removal), cached(addition)), user(text('next'))) }, {
    [ignore('system[*].cache_control')]: 2, [ignore('messages[*].content[*].cache_control')]: 3,
    [ignore('messages[*].content[*].tool_addition')]: 1, lossy_system_tool_removal_flattened: 1,
  }),
  'cache-control-user': specimen(conversation(user(...[text('one'), image, search, result([cached(text('result')), cached(image), cached(search), cached(document), cached(reference)]), document].map(cached))), {
    [ignore('messages[*].content[*].cache_control')]: 5, [ignore('messages[*].content[*].content[*].cache_control')]: 5,
    lossy_search_result_flattened: 2, lossy_tool_reference_flattened: 1, lossy_document_flattened: 2,
  }, { acceptToolReference: true }),
  'cache-control-assistant': specimen(conversation(assistant(...[thinking, redacted, text('next'), call(), call('server_tool_use'), call('mcp_tool_use', { server_name: 'synthetic' }), mcp_result, server_result].map(cached))), {
    [ignore('messages[*].content[*].cache_control')]: 8, [ignore('messages[*].content[*].server_name')]: 1,
    lossy_thinking_omitted_from_prompt: 2, lossy_server_tool_result_stringified: 1,
  }),
}
